using System.Globalization;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>
/// The cell rules of a time-series file: what a date, a price and a volume may look like. The date is the calendar day as written (a time and an offset are read and dropped,
/// never converted); a price is a plain decimal; a volume is an integer. A cell that breaks a rule is refused with a code, never repaired.
/// </summary>
internal static class UserSeriesCellParser
{
    // The written form of a day in the messages, the preview table and the stored-file queries of the user series.
    private const string DayFormat = "yyyy-MM-dd";

    private const int CompactDateLength = 8;
    private const int SeparatedDateLength = 10;
    private const int HoursPerDay = 24;
    private const int MinutesPerHour = 60;
    private const int MaxOffsetHours = 14;

    private static readonly char[] DateSeparators = { '-', '/' };

    /// <summary>
    /// Reads a date: <c>yyyy-MM-dd</c>, <c>yyyy/MM/dd</c>, <c>yyyyMMdd</c>, or <c>yyyy-MM-dd</c> followed by a time
    /// (<c>THH:mm[:ss[.f]]</c> or a space and <c>HH:mm[:ss[.f]]</c>, then optionally <c>Z</c> or <c>±HH:mm</c>). The day is the one written.
    /// </summary>
    /// <param name="date">The day (midnight, kind unspecified) when the text is a date.</param>
    /// <returns>True when the text has a date format (the range is not checked here; see <see cref="IsInRange"/>).</returns>
    public static bool TryParseDate(string cell, out DateTime date)
    {
        date = default;
        string text = cell.Trim();
        int year, month, day;
        string rest;

        if (text.Length == CompactDateLength && IsDigits(text))
        {
            year = int.Parse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture);
            month = int.Parse(text.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture);
            day = int.Parse(text.AsSpan(6, 2), NumberStyles.None, CultureInfo.InvariantCulture);
            rest = string.Empty;
        }
        else if (text.Length >= SeparatedDateLength
                 && Array.IndexOf(DateSeparators, text[4]) >= 0
                 && text[7] == text[4]
                 && IsDigits(text.AsSpan(0, 4)) && IsDigits(text.AsSpan(5, 2)) && IsDigits(text.AsSpan(8, 2)))
        {
            year = int.Parse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture);
            month = int.Parse(text.AsSpan(5, 2), NumberStyles.None, CultureInfo.InvariantCulture);
            day = int.Parse(text.AsSpan(8, 2), NumberStyles.None, CultureInfo.InvariantCulture);
            rest = text[SeparatedDateLength..];

            // A time part is only defined for the ISO form (hyphens).
            if (rest.Length > 0 && (text[4] != '-' || !IsTimePart(rest)))
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateTime(year, month, day);
        return true;
    }

    /// <summary>
    /// True when the cell is the separated ISO form <c>yyyy-MM-dd</c> followed by a valid time part (same grammar as <see cref="TryParseDate"/>:
    /// <c>THH:mm[:ss[.f]]</c> or a space and <c>HH:mm[:ss[.f]]</c>, then optionally <c>Z</c> or <c>±HH:mm</c>). Pure; the calendar validity of the day is not checked
    /// (that is <see cref="TryParseDate"/>'s rule).
    /// </summary>
    public static bool HasTimePart(string cell)
    {
        string text = cell.Trim();
        return text.Length > SeparatedDateLength
            && text[4] == '-' && text[7] == '-'
            && IsDigits(text.AsSpan(0, 4)) && IsDigits(text.AsSpan(5, 2)) && IsDigits(text.AsSpan(8, 2))
            && IsTimePart(text[SeparatedDateLength..]);
    }

    /// <summary>The day of <paramref name="date"/> as <c>yyyy-MM-dd</c>, independent of the culture.</summary>
    public static string FormatDay(DateTime date) => date.ToString(DayFormat, CultureInfo.InvariantCulture);

    /// <summary>True when <paramref name="date"/> lies between <see cref="UserSeriesImportLimits.MinDate"/> and <see cref="UserSeriesImportLimits.MaxDate"/>.</summary>
    public static bool IsInRange(DateTime date) => date >= UserSeriesImportLimits.MinDate && date <= UserSeriesImportLimits.MaxDate;

    /// <summary>
    /// Reads a price: an optional sign, digits and an optional decimal point. No thousands separator, exponent, currency sign or parenthesis.
    /// </summary>
    /// <returns>Null when the cell is valid; <see cref="UserSeriesErrorCode.CellEmpty"/> or <see cref="UserSeriesErrorCode.NumberFormat"/> otherwise.</returns>
    public static UserSeriesErrorCode? TryParsePrice(string cell, out decimal price)
    {
        price = 0m;
        string text = cell.Trim();
        if (text.Length == 0)
        {
            return UserSeriesErrorCode.CellEmpty;
        }

        return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out price)
            ? null
            : UserSeriesErrorCode.NumberFormat;
    }

    /// <summary>
    /// Reads a volume: an integer, or an integer followed by a point and zeros only (<c>1000.0</c>). Any other fraction is refused.
    /// An empty cell is not handled here (the caller reads it as 0 and counts it).
    /// </summary>
    public static bool TryParseVolume(string cell, out long volume)
    {
        volume = 0;
        string text = cell.Trim();
        int point = text.IndexOf('.');
        if (point >= 0)
        {
            ReadOnlySpan<char> fraction = text.AsSpan(point + 1);
            if (fraction.IsEmpty || fraction.ContainsAnyExcept('0'))
            {
                return false;
            }

            text = text[..point];
        }

        return text.Length > 0
            && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out volume);
    }

    private static bool IsDigits(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return false;
        }

        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    // [T| ]HH:mm[:ss[.fraction]][Z|+HH:mm|-HH:mm]
    private static bool IsTimePart(string rest)
    {
        if (rest.Length < 6 || (rest[0] != 'T' && rest[0] != ' '))
        {
            return false;
        }

        int i = 1;
        if (!TryReadTwoDigits(rest, ref i, HoursPerDay) || i >= rest.Length || rest[i] != ':')
        {
            return false;
        }

        i++;
        if (!TryReadTwoDigits(rest, ref i, MinutesPerHour))
        {
            return false;
        }

        if (i < rest.Length && rest[i] == ':')
        {
            i++;
            if (!TryReadTwoDigits(rest, ref i, MinutesPerHour))
            {
                return false;
            }

            if (i < rest.Length && rest[i] == '.')
            {
                int start = ++i;
                while (i < rest.Length && char.IsAsciiDigit(rest[i]))
                {
                    i++;
                }

                if (i == start)
                {
                    return false;
                }
            }
        }

        if (i == rest.Length)
        {
            return true;
        }

        if (rest[i] == 'Z')
        {
            return i == rest.Length - 1;
        }

        if (rest[i] != '+' && rest[i] != '-')
        {
            return false;
        }

        i++;
        if (!TryReadTwoDigits(rest, ref i, MaxOffsetHours + 1) || i >= rest.Length || rest[i] != ':')
        {
            return false;
        }

        i++;
        return TryReadTwoDigits(rest, ref i, MinutesPerHour) && i == rest.Length;
    }

    private static bool TryReadTwoDigits(string text, ref int index, int exclusiveMax)
    {
        if (index + 2 > text.Length || !char.IsAsciiDigit(text[index]) || !char.IsAsciiDigit(text[index + 1]))
        {
            return false;
        }

        int value = (text[index] - '0') * 10 + (text[index + 1] - '0');
        if (value >= exclusiveMax)
        {
            return false;
        }

        index += 2;
        return true;
    }
}
