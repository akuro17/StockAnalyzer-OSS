using System;
using System.Buffers;
using System.Text;

namespace StockAnalyzer.Core.Common;

/// <summary>
/// Shared UTF-16 storability validation (rejects NUL <c>U+0000</c> and unpaired surrogates).
/// </summary>
public static class StorableTextValidator
{
    public static bool IsStorableText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        ReadOnlySpan<char> rest = text;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out Rune rune, out int consumed) != OperationStatus.Done || rune.Value == 0)
            {
                return false;
            }

            rest = rest[consumed..];
        }

        return true;
    }
}
