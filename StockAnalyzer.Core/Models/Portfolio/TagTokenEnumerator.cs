using System;

namespace StockAnalyzer.Core.Models.Portfolio;

/// <summary>
/// Zero-allocation enumerator over comma- or semicolon-separated tag tokens in a <see cref="ReadOnlySpan{T}"/>.
/// Each yielded token is trimmed and empty tokens are skipped automatically.
/// </summary>
public ref struct TagTokenEnumerator
{
    private ReadOnlySpan<char> _remaining;
    private ReadOnlySpan<char> _current;

    public TagTokenEnumerator(ReadOnlySpan<char> tags)
    {
        _remaining = tags;
        _current = ReadOnlySpan<char>.Empty;
    }

    public ReadOnlySpan<char> Current => _current;

    public TagTokenEnumerator GetEnumerator() => this;

    public bool MoveNext()
    {
        while (!_remaining.IsEmpty)
        {
            int separatorIndex = _remaining.IndexOfAny(',', ';');
            ReadOnlySpan<char> candidate;
            if (separatorIndex >= 0)
            {
                candidate = _remaining.Slice(0, separatorIndex).Trim();
                _remaining = _remaining.Slice(separatorIndex + 1);
            }
            else
            {
                candidate = _remaining.Trim();
                _remaining = ReadOnlySpan<char>.Empty;
            }

            if (!candidate.IsEmpty)
            {
                _current = candidate;
                return true;
            }
        }

        _current = ReadOnlySpan<char>.Empty;
        return false;
    }
}
