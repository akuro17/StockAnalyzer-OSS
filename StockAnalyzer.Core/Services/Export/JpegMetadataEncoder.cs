using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using StockAnalyzer.Core.Models.Export;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Injects standard JPEG APP1 EXIF metadata segments without external dependencies.
/// Stores summary metadata in IFD0 (ImageDescription, Software, DateTime) and full UTF-16LE
/// structured metadata (including Japanese company names) in ExifIFD UserComment.
/// </summary>
public static class JpegMetadataEncoder
{
    private const ushort TiffLittleEndian = 0x4949; // "II"
    private const ushort TiffMagic = 0x002A;
    private const ushort TypeAscii = 2;
    private const ushort TypeLong = 4;
    private const ushort TypeUndefined = 7;

    private const ushort TagImageDescription = 0x010E;
    private const ushort TagSoftware = 0x0131;
    private const ushort TagDateTime = 0x0132;
    private const ushort TagExifIfdPointer = 0x8769;
    private const ushort TagDateTimeOriginal = 0x9003;
    private const ushort TagUserComment = 0x9286;

    private const int MaxApp1PayloadBytes = 65533; // 65535 - 2-byte segment length
    private const int MaxImageDescriptionBytes = 4096;

    private static readonly byte[] ExifHeader = "Exif\0\0"u8.ToArray();
    private static readonly byte[] UnicodePrefix = "UNICODE\0"u8.ToArray();

    /// <summary>
    /// Injects an EXIF APP1 segment into the provided JPEG byte span.
    /// If the input is not a valid JPEG SOI stream, returns the original bytes unchanged.
    /// </summary>
    public static byte[] InjectMetadata(ReadOnlySpan<byte> jpegBytes, ChartImageMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        if (jpegBytes.Length < 4 || jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8)
        {
            return jpegBytes.ToArray();
        }

        var entries = ChartImageMetadataFormatter.BuildEntries(metadata);
        byte[] descriptionBytes = BuildNullTerminatedUtf8Bounded(BuildSummaryDescription(metadata), MaxImageDescriptionBytes);
        byte[] softwareBytes = BuildNullTerminatedUtf8Bounded(
            ChartImageMetadataFormatter.FormatSoftware(metadata.ApplicationName, metadata.Version),
            256);
        byte[] dateTimeBytes = Encoding.ASCII.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{metadata.GeneratedAt:yyyy:MM:dd HH:mm:ss}\0"));
        string userCommentJson = BuildUserCommentJson(entries);

        byte[] app1Payload = BuildExifApp1Payload(descriptionBytes, softwareBytes, dateTimeBytes, userCommentJson);

        int insertOffset = FindInsertionOffsetAfterApp0(jpegBytes);

        using var ms = new MemoryStream(jpegBytes.Length + 4 + app1Payload.Length);
        ms.Write(jpegBytes[..insertOffset]);

        Span<byte> markerAndLen = stackalloc byte[4];
        markerAndLen[0] = 0xFF;
        markerAndLen[1] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(markerAndLen.Slice(2, 2), (ushort)(2 + app1Payload.Length));
        ms.Write(markerAndLen);
        ms.Write(app1Payload);

        ms.Write(jpegBytes[insertOffset..]);
        return ms.ToArray();
    }

    private static int FindInsertionOffsetAfterApp0(ReadOnlySpan<byte> jpegBytes)
    {
        int offset = 2;
        if (offset + 4 <= jpegBytes.Length && jpegBytes[offset] == 0xFF && jpegBytes[offset + 1] == 0xE0)
        {
            ushort app0Len = BinaryPrimitives.ReadUInt16BigEndian(jpegBytes.Slice(offset + 2, 2));
            if (app0Len >= 2 && offset + 2 + app0Len <= jpegBytes.Length)
            {
                return offset + 2 + app0Len;
            }
        }
        return 2;
    }

    private static byte[] BuildExifApp1Payload(
        byte[] descriptionBytes,
        byte[] softwareBytes,
        byte[] dateTimeBytes,
        string userCommentText)
    {
        const int tiffHeaderSize = 8;
        const int ifd0Count = 4;
        const int exifIfdCount = 2;
        int ifd0Size = 2 + (ifd0Count * 12) + 4;
        int exifIfdSize = 2 + (exifIfdCount * 12) + 4;

        int descValueSize = descriptionBytes.Length > 4 ? descriptionBytes.Length : 0;
        int softValueSize = softwareBytes.Length > 4 ? softwareBytes.Length : 0;
        int dateValueSize = dateTimeBytes.Length; // 20 bytes (> 4)

        int fixedExifBytes = ExifHeader.Length
            + tiffHeaderSize
            + ifd0Size + descValueSize + softValueSize + dateValueSize
            + exifIfdSize + dateTimeBytes.Length + UnicodePrefix.Length;

        int maxCommentBytes = Math.Max(0, MaxApp1PayloadBytes - fixedExifBytes);
        maxCommentBytes &= ~1; // Even byte count for UTF-16LE

        byte[] commentUtf16Bytes = EncodeUtf16LeBounded(userCommentText, maxCommentBytes);
        int userCommentTotalCount = UnicodePrefix.Length + commentUtf16Bytes.Length;

        int descOffset = tiffHeaderSize + ifd0Size;
        int softOffset = descOffset + descValueSize;
        int dateOffset = softOffset + softValueSize;
        int exifIfdOffset = dateOffset + dateValueSize;
        int origDateOffset = exifIfdOffset + exifIfdSize;
        int userCommentOffset = origDateOffset + dateTimeBytes.Length;
        int totalTiffSize = userCommentOffset + userCommentTotalCount;

        var payload = new byte[ExifHeader.Length + totalTiffSize];
        Buffer.BlockCopy(ExifHeader, 0, payload, 0, ExifHeader.Length);
        var tiff = payload.AsSpan(ExifHeader.Length);

        // TIFF Header (Little-Endian)
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.Slice(0, 2), TiffLittleEndian);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.Slice(2, 2), TiffMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.Slice(4, 4), (uint)tiffHeaderSize);

        // IFD0
        int pos = tiffHeaderSize;
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.Slice(pos, 2), ifd0Count);
        pos += 2;

        WriteIfdBytesOrOffsetEntry(tiff.Slice(pos, 12), TagImageDescription, TypeAscii, descriptionBytes, descOffset);
        pos += 12;
        WriteIfdBytesOrOffsetEntry(tiff.Slice(pos, 12), TagSoftware, TypeAscii, softwareBytes, softOffset);
        pos += 12;
        WriteIfdBytesOrOffsetEntry(tiff.Slice(pos, 12), TagDateTime, TypeAscii, dateTimeBytes, dateOffset);
        pos += 12;
        WriteIfdScalarEntry(tiff.Slice(pos, 12), TagExifIfdPointer, TypeLong, 1, (uint)exifIfdOffset);
        pos += 12;

        // Next IFD offset = 0
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.Slice(pos, 4), 0);

        if (descValueSize > 0)
        {
            descriptionBytes.CopyTo(tiff.Slice(descOffset));
        }
        if (softValueSize > 0)
        {
            softwareBytes.CopyTo(tiff.Slice(softOffset));
        }
        dateTimeBytes.CopyTo(tiff.Slice(dateOffset));

        // Exif Sub-IFD
        int epos = exifIfdOffset;
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.Slice(epos, 2), exifIfdCount);
        epos += 2;

        WriteIfdBytesOrOffsetEntry(tiff.Slice(epos, 12), TagDateTimeOriginal, TypeAscii, dateTimeBytes, origDateOffset);
        epos += 12;
        WriteIfdScalarEntry(tiff.Slice(epos, 12), TagUserComment, TypeUndefined, (uint)userCommentTotalCount, (uint)userCommentOffset);
        epos += 12;

        BinaryPrimitives.WriteUInt32LittleEndian(tiff.Slice(epos, 4), 0);

        dateTimeBytes.CopyTo(tiff.Slice(origDateOffset));
        UnicodePrefix.CopyTo(tiff.Slice(userCommentOffset));
        commentUtf16Bytes.CopyTo(tiff.Slice(userCommentOffset + UnicodePrefix.Length));

        return payload;
    }

    private static void WriteIfdBytesOrOffsetEntry(Span<byte> entry, ushort tag, ushort type, byte[] data, int offsetIfExternal)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(0, 2), tag);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(2, 2), type);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(4, 4), (uint)data.Length);
        var valSlot = entry.Slice(8, 4);
        if (data.Length <= 4)
        {
            valSlot.Clear();
            data.CopyTo(valSlot);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(valSlot, (uint)offsetIfExternal);
        }
    }

    private static void WriteIfdScalarEntry(Span<byte> entry, ushort tag, ushort type, uint count, uint valueOrOffset)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(0, 2), tag);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(2, 2), type);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(4, 4), count);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(8, 4), valueOrOffset);
    }

    private static string BuildSummaryDescription(ChartImageMetadata metadata)
    {
        var parts = new List<string>(5);
        var symbol = ChartImageMetadataFormatter.TrimOrEmpty(metadata.Symbol);
        var company = ChartImageMetadataFormatter.TrimOrEmpty(metadata.CompanyName);
        var timeframe = ChartImageMetadataFormatter.TrimOrEmpty(metadata.Timeframe);
        var indicators = ChartImageMetadataFormatter.TrimOrEmpty(metadata.IndicatorsSummary);

        if (!string.IsNullOrEmpty(symbol)) parts.Add(symbol);
        if (!string.IsNullOrEmpty(company)) parts.Add(company);
        if (!string.IsNullOrEmpty(timeframe)) parts.Add(timeframe);
        if (metadata.StartDate.HasValue && metadata.EndDate.HasValue)
        {
            parts.Add(ChartImageMetadataFormatter.FormatDateRange(metadata.StartDate.Value, metadata.EndDate.Value));
        }
        if (!string.IsNullOrEmpty(indicators)) parts.Add(indicators);

        return parts.Count > 0 ? string.Join(" | ", parts) : "StockAnalyzer Chart";
    }

    private static readonly JsonSerializerOptions RelaxedJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string BuildUserCommentJson(List<(string Key, string Value)> entries)
    {
        var dict = new Dictionary<string, string>(entries.Count, StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            dict[key] = value;
        }
        return JsonSerializer.Serialize(dict, RelaxedJsonOptions);
    }

    private static byte[] BuildNullTerminatedUtf8Bounded(string text, int maxTotalBytes)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [0x00];
        }

        int maxContentBytes = Math.Max(0, maxTotalBytes - 1);
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        if (utf8.Length > maxContentBytes)
        {
            int len = maxContentBytes;
            // Avoid splitting multi-byte UTF-8 sequences (10xxxxxx continuation bytes)
            while (len > 0 && (utf8[len] & 0xC0) == 0x80)
            {
                len--;
            }
            var bounded = new byte[len + 1];
            Buffer.BlockCopy(utf8, 0, bounded, 0, len);
            bounded[len] = 0x00;
            return bounded;
        }

        var result = new byte[utf8.Length + 1];
        Buffer.BlockCopy(utf8, 0, result, 0, utf8.Length);
        result[utf8.Length] = 0x00;
        return result;
    }

    internal static byte[] EncodeUtf16LeBounded(string text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text) || maxBytes < 2)
        {
            return Array.Empty<byte>();
        }

        int maxChars = maxBytes / 2;
        if (text.Length > maxChars)
        {
            int cut = maxChars;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
            {
                cut--;
            }
            text = text[..cut];
        }

        return Encoding.Unicode.GetBytes(text);
    }
}
