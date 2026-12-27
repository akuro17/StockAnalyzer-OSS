using System;
using System.Collections;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Zero-copy read-only window over an existing sorted <see cref="IReadOnlyList{T}"/> of candles.
/// Used by anchored and visible-start drawing calculations without allocating sublists.
/// </summary>
internal sealed class CandleWindowSlice : IReadOnlyList<CoreCandleData>
{
    private readonly IReadOnlyList<CoreCandleData> _source;
    private readonly int _offset;

    public CandleWindowSlice(IReadOnlyList<CoreCandleData> source, int offset, int? count = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (offset < 0 || offset > source.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        int resolvedCount = count ?? (source.Count - offset);
        if (resolvedCount < 0 || offset + resolvedCount > source.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        _source = source;
        _offset = offset;
        Count = resolvedCount;
    }

    public int Count { get; }

    public CoreCandleData this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            return _source[_offset + index];
        }
    }

    public IEnumerator<CoreCandleData> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
        {
            yield return _source[_offset + i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
