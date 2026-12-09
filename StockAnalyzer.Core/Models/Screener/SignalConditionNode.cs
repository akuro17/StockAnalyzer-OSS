using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Models.Screener;

/// <summary>
/// One node of the saved AND/OR structure of a signal bundle. A leaf has <see cref="Entry"/> (an index into <see cref="BundledSignalCondition.Conditions"/>, the only
/// store of the comparisons) and no <see cref="Children"/>; a group has <see cref="Children"/> and no <see cref="Entry"/>. <see cref="Operator"/> and
/// <see cref="Name"/> describe a group and mean nothing on a leaf.
/// </summary>
public sealed class SignalConditionNode
{
    public LogicalOperator Operator { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Entry { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SignalConditionNode>? Children { get; set; }
}

/// <summary>The conversion between a bundle (flat entry list plus optional structure) and a Screener condition tree.</summary>
public static class SignalBundleStructure
{
    /// <summary>
    /// Stores <paramref name="tree"/> in <paramref name="bundle"/>: its comparisons in depth-first order, and the structure only when it is more than the AND of
    /// them (so that a plain bundle is written exactly as before the structure existed).
    /// </summary>
    public static void Store(BundledSignalCondition bundle, ScreenerConditionGroup tree)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(tree);

        var entries = new List<ScreenerIndicatorEntry>();
        SignalConditionNode root = Describe(tree, entries);
        bool isPlainAnd = tree.Operator == LogicalOperator.And && tree.Name is null && tree.Children.All(child => child is ScreenerConditionLeaf);

        bundle.Conditions = new ObservableCollection<ScreenerIndicatorEntry>(entries);
        bundle.Structure = isPlainAnd ? null : root;
    }

    /// <summary>
    /// The condition tree of <paramref name="bundle"/> over copies of its entries; null when the stored structure is invalid. Without a structure it is the AND of
    /// the entries. A structure is valid only when it names every entry exactly once and every node is either a leaf or a group; an invalid one is never replaced
    /// by the AND of the entries.
    /// </summary>
    public static ScreenerConditionGroup? ToTree(BundledSignalCondition bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        IReadOnlyList<ScreenerIndicatorEntry> entries = bundle.Conditions?.ToList() ?? new List<ScreenerIndicatorEntry>();

        if (bundle.Structure is not { } structure)
        {
            return new ScreenerConditionGroup(
                LogicalOperator.And,
                entries.Where(entry => entry is not null).Select(entry => (IScreenerConditionNode)new ScreenerConditionLeaf(entry.Clone())).ToImmutableArray());
        }

        var used = new bool[entries.Count];
        return structure.Entry is null && Build(structure, entries, used) is ScreenerConditionGroup root && used.All(isUsed => isUsed) ? root : null;
    }

    private static SignalConditionNode Describe(ScreenerConditionGroup group, List<ScreenerIndicatorEntry> entries)
    {
        var node = new SignalConditionNode { Operator = group.Operator, Name = group.Name, Children = new List<SignalConditionNode>() };
        foreach (IScreenerConditionNode child in group.Children)
        {
            if (child is ScreenerConditionLeaf leaf)
            {
                node.Children.Add(new SignalConditionNode { Entry = entries.Count });
                entries.Add(leaf.Entry);
            }
            else
            {
                node.Children.Add(Describe((ScreenerConditionGroup)child, entries));
            }
        }

        return node;
    }

    private static IScreenerConditionNode? Build(SignalConditionNode node, IReadOnlyList<ScreenerIndicatorEntry> entries, bool[] used)
    {
        if (node.Entry is { } index)
        {
            if (node.Children is not null || index < 0 || index >= entries.Count || used[index] || entries[index] is null)
            {
                return null;
            }

            used[index] = true;
            return new ScreenerConditionLeaf(entries[index].Clone());
        }

        if (node.Children is null || !Enum.IsDefined(node.Operator))
        {
            return null;
        }

        var children = ImmutableArray.CreateBuilder<IScreenerConditionNode>(node.Children.Count);
        foreach (SignalConditionNode child in node.Children)
        {
            if (child is null || Build(child, entries, used) is not { } built)
            {
                return null;
            }

            children.Add(built);
        }

        return new ScreenerConditionGroup(node.Operator, children.ToImmutable(), node.Name);
    }
}
