using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Services;

/// <summary>Edits only the physical metadata tag, returning the committed value (null means clear).</summary>
public interface IMetadataTagWriter
{
    Task<string?> EditTagAsync(string symbol, MetadataTagEdit edit);
    Task<string?> ReadStoredTagAsync(string symbol);
}

/// <summary>An immutable user operation, not a snapshot of the displayed metadata row.</summary>
public sealed class MetadataTagEdit
{
    private enum Operation { Replace, Add, Remove }
    private readonly Operation _operation;
    private readonly string? _value;
    private readonly string[] _tokens;
    private readonly bool _compact;

    private MetadataTagEdit(Operation operation, string? value, string[] tokens, bool compact)
        => (_operation, _value, _tokens, _compact) = (operation, value, tokens, compact);

    public static MetadataTagEdit Replace(string? value) => new(Operation.Replace, value, [], false);
    public static MetadataTagEdit Add(IReadOnlyList<string> tokens, bool compact = false)
        => new(Operation.Add, null, tokens?.ToArray() ?? throw new ArgumentNullException(nameof(tokens)), compact);
    public static MetadataTagEdit Remove(IReadOnlyList<string> tokens, bool compact = false)
        => new(Operation.Remove, null, tokens?.ToArray() ?? throw new ArgumentNullException(nameof(tokens)), compact);

    public static List<string> ParseUniqueTags(string? value)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ReadOnlySpan<char> token in new TagTokenEnumerator(value.AsSpan()))
        {
            string text = token.ToString();
            if (seen.Add(text)) list.Add(text);
        }
        return list;
    }

    internal string? Apply(string? stored)
    {
        if (_operation == Operation.Replace) return string.IsNullOrEmpty(_value) ? null : _value;
        if (_tokens.Length == 0) return stored;
        var current = ParseUniqueTags(stored);
        bool changed = false;
        foreach (var token in _tokens)
        {
            if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("A tag cannot be blank.");
            int index = current.FindIndex(t => StringComparer.OrdinalIgnoreCase.Equals(t, token));
            if (_operation == Operation.Add && index < 0) { current.Add(token); changed = true; }
            if (_operation == Operation.Remove && index >= 0) { current.RemoveAt(index); changed = true; }
        }
        return !changed ? stored : current.Count == 0 ? null : string.Join(_compact ? "," : ", ", current);
    }
}
