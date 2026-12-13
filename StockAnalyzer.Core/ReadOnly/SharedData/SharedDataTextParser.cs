using System.Buffers;
using System.Globalization;

namespace StockAnalyzer.Core.ReadOnly.SharedData;

public static class SharedDataTextParser
{
    public static bool IsNullToken(ReadOnlySpan<char> token)
    {
        var trimmed = token.Trim();
        return trimmed.IsEmpty || trimmed.Equals("null".AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    public static string? ParseNullableString(ReadOnlySpan<char> token)
    {
        var trimmed = token.Trim();
        return IsNullToken(trimmed) ? null : trimmed.ToString();
    }

    public static string? ParseNullableCsvString(ReadOnlySpan<char> token)
    {
        var trimmed = token.Trim();
        if (IsNullToken(trimmed))
        {
            return null;
        }

        if (trimmed.IndexOf("\"\"".AsSpan(), StringComparison.Ordinal) < 0)
        {
            return trimmed.ToString();
        }

        return trimmed.ToString().Replace("\"\"", "\"", StringComparison.Ordinal);
    }

    public static int? ParseNullableInt(ReadOnlySpan<char> token)
    {
        var trimmed = token.Trim();
        if (IsNullToken(trimmed))
        {
            return null;
        }

        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    public static decimal? ParseNullableDecimal(ReadOnlySpan<char> token)
    {
        var trimmed = token.Trim();
        if (IsNullToken(trimmed))
        {
            return null;
        }

        return decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    public static bool? ParseNullableBool(ReadOnlySpan<char> token)
    {
        var trimmed = token.Trim();
        if (IsNullToken(trimmed))
        {
            return null;
        }

        if (trimmed.Equals("true".AsSpan(), StringComparison.OrdinalIgnoreCase) || trimmed.SequenceEqual("1".AsSpan()))
        {
            return true;
        }

        if (trimmed.Equals("false".AsSpan(), StringComparison.OrdinalIgnoreCase) || trimmed.SequenceEqual("0".AsSpan()))
        {
            return false;
        }

        return null;
    }

    public static int SplitCsvLine(ReadOnlySpan<char> line, Span<Range> destination)
    {
        SplitCsvLineCore(line, destination, out var count);
        return count;
    }

    public static Span<Range> SplitCsvLineWithFallback(
        ReadOnlySpan<char> line,
        Span<Range> stackBuffer,
        out Range[]? rentedBuffer,
        out int fieldCount)
    {
        rentedBuffer = null;
        if (SplitCsvLineCore(line, stackBuffer, out fieldCount))
        {
            return stackBuffer;
        }

        var capacity = Math.Max(stackBuffer.Length * 2, 64);
        while (true)
        {
            var rented = ArrayPool<Range>.Shared.Rent(capacity);
            if (SplitCsvLineCore(line, rented, out fieldCount))
            {
                rentedBuffer = rented;
                return rented.AsSpan();
            }

            ArrayPool<Range>.Shared.Return(rented);
            capacity *= 2;
        }
    }

    private static bool SplitCsvLineCore(ReadOnlySpan<char> line, Span<Range> destination, out int count)
    {
        if (line.Length > 0 && line[^1] == '\r')
        {
            line = line[..^1];
        }

        count = 0;
        var index = 0;
        var length = line.Length;

        while (index <= length)
        {
            if (count >= destination.Length)
            {
                return false;
            }

            if (index == length)
            {
                destination[count++] = new Range(index, index);
                return true;
            }

            if (line[index] == '"')
            {
                var start = index + 1;
                index++;
                while (index < length)
                {
                    if (line[index] == '"')
                    {
                        if (index + 1 < length && line[index + 1] == '"')
                        {
                            index += 2;
                            continue;
                        }

                        break;
                    }

                    index++;
                }

                var end = index;
                destination[count++] = new Range(start, end);

                if (index < length && line[index] == '"')
                {
                    index++;
                }

                if (index < length && line[index] == ',')
                {
                    index++;
                    if (index == length)
                    {
                        if (count >= destination.Length)
                        {
                            return false;
                        }

                        destination[count++] = new Range(index, index);
                        return true;
                    }
                }
                else
                {
                    return true;
                }
            }
            else
            {
                var start = index;
                var commaOffset = line[index..].IndexOf(',');
                if (commaOffset < 0)
                {
                    destination[count++] = new Range(start, length);
                    return true;
                }

                var end = index + commaOffset;
                destination[count++] = new Range(start, end);
                index = end + 1;
                if (index == length)
                {
                    if (count >= destination.Length)
                    {
                        return false;
                    }

                    destination[count++] = new Range(index, index);
                    return true;
                }
            }
        }

        return true;
    }
}
