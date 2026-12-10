using System.Text;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>
/// Turns the bytes of an import file into text. A byte order mark chooses UTF-8, UTF-16 little endian or UTF-16 big endian; without one the bytes must be valid UTF-8.
/// Shift_JIS and every other code page are not supported (the caller asks the user to save the file as UTF-8).
/// </summary>
internal static class UserSeriesTextDecoder
{
    // The byte order marks: UTF-8 EF BB BF, UTF-16 little endian FF FE, UTF-16 big endian FE FF.
    private static readonly byte[] Utf8Bom = { 0xEF, 0xBB, 0xBF };
    private static readonly byte[] Utf16LittleEndianBom = { 0xFF, 0xFE };
    private static readonly byte[] Utf16BigEndianBom = { 0xFE, 0xFF };

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly UnicodeEncoding StrictUtf16LittleEndian = new(false, false, true);
    private static readonly UnicodeEncoding StrictUtf16BigEndian = new(true, false, true);

    /// <summary>Decodes <paramref name="bytes"/>; false when the bytes are not valid in the encoding their byte order mark (or the absence of one) names.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, out string text)
    {
        try
        {
            if (bytes.StartsWith(Utf8Bom))
            {
                text = StrictUtf8.GetString(bytes[Utf8Bom.Length..]);
            }
            else if (bytes.StartsWith(Utf16LittleEndianBom))
            {
                text = StrictUtf16LittleEndian.GetString(bytes[Utf16LittleEndianBom.Length..]);
            }
            else if (bytes.StartsWith(Utf16BigEndianBom))
            {
                text = StrictUtf16BigEndian.GetString(bytes[Utf16BigEndianBom.Length..]);
            }
            else
            {
                text = StrictUtf8.GetString(bytes);
            }

            return true;
        }
        catch (Exception ex) when (ex is DecoderFallbackException or ArgumentException)
        {
            text = string.Empty;
            return false;
        }
    }
}
