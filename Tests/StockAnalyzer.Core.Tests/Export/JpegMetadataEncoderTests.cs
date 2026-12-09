using System;
using System.Buffers.Binary;
using System.Text;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public class JpegMetadataEncoderTests
{
    private static readonly byte[] MinimalValidJpegWithApp0 =
    [
        0xFF, 0xD8,                         // SOI
        0xFF, 0xE0, 0x00, 0x10,             // APP0, len = 16
        0x4A, 0x46, 0x49, 0x46, 0x00,       // "JFIF\0"
        0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
        0xFF, 0xD9                          // EOI
    ];

    [Fact]
    public void InjectMetadata_WithValidJpeg_InjectsApp1ExifAfterApp0WithUnicodeUserComment()
    {
        // Japanese company name with surrounding whitespace ("Toyota Motor") to verify UTF-16LE EXIF UserComment and trimming.
        const string expectedCompany = "\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA";
        var metadata = new ChartImageMetadata
        {
            Symbol = "7203",
            CompanyName = $"  {expectedCompany}  ",
            Timeframe = "Daily",
            StartDate = new DateTime(2025, 1, 1),
            EndDate = new DateTime(2026, 8, 20),
            IndicatorsSummary = "SMA(20), RSI(14)",
            GeneratedAt = new DateTime(2026, 8, 20, 11, 22, 33, DateTimeKind.Utc)
        };

        var result = JpegMetadataEncoder.InjectMetadata(MinimalValidJpegWithApp0, metadata);

        Assert.True(result.Length > MinimalValidJpegWithApp0.Length);
        Assert.Equal(0xFF, result[0]);
        Assert.Equal(0xD8, result[1]);
        // APP0 stays at offset 2..19 (len 16 => total 18 bytes)
        Assert.Equal(0xFF, result[2]);
        Assert.Equal(0xE0, result[3]);

        // APP1 must appear right after APP0 (offset 20)
        int app1Offset = 20;
        Assert.Equal(0xFF, result[app1Offset]);
        Assert.Equal(0xE1, result[app1Offset + 1]);
        ushort app1Length = BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(app1Offset + 2, 2));
        Assert.True(app1Length <= 65535);
        Assert.Equal(MinimalValidJpegWithApp0.Length + 2 + app1Length, result.Length);

        var payload = result.AsSpan(app1Offset + 4, app1Length - 2);
        Assert.Equal("Exif\0\0"u8.ToArray(), payload[..6].ToArray());

        var tiff = payload[6..];
        Assert.Equal((byte)'I', tiff[0]);
        Assert.Equal((byte)'I', tiff[1]);
        Assert.Equal((ushort)0x002A, BinaryPrimitives.ReadUInt16LittleEndian(tiff.Slice(2, 2)));

        // Parse IFD0
        uint ifd0Offset = BinaryPrimitives.ReadUInt32LittleEndian(tiff.Slice(4, 4));
        ushort ifd0Count = BinaryPrimitives.ReadUInt16LittleEndian(tiff.Slice((int)ifd0Offset, 2));
        Assert.Equal(4, ifd0Count);

        uint exifIfdOffset = 0;
        string? software = null;
        string? description = null;
        for (int i = 0; i < ifd0Count; i++)
        {
            var entry = tiff.Slice((int)ifd0Offset + 2 + i * 12, 12);
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(0, 2));
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(4, 4));
            uint valOrOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(8, 4));
            if (tag == 0x8769) exifIfdOffset = valOrOffset;
            if (tag == 0x0131) software = Encoding.UTF8.GetString(tiff.Slice((int)valOrOffset, (int)count - 1));
            if (tag == 0x010E) description = Encoding.UTF8.GetString(tiff.Slice((int)valOrOffset, (int)count - 1));
        }

        Assert.Equal("StockAnalyzer v1.0.0", software);
        Assert.Contains("7203", description);
        // Expected Japanese company name decoded from IFD0 ImageDescription.
        Assert.Contains("\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA", description);
        Assert.True(exifIfdOffset > 0);

        // Parse Exif Sub-IFD UserComment
        ushort exifCount = BinaryPrimitives.ReadUInt16LittleEndian(tiff.Slice((int)exifIfdOffset, 2));
        Assert.Equal(2, exifCount);
        string? userComment = null;
        for (int i = 0; i < exifCount; i++)
        {
            var entry = tiff.Slice((int)exifIfdOffset + 2 + i * 12, 12);
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(0, 2));
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(4, 4));
            uint valOrOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(8, 4));
            if (tag == 0x9286)
            {
                var rawComment = tiff.Slice((int)valOrOffset, (int)count);
                Assert.Equal("UNICODE\0"u8.ToArray(), rawComment[..8].ToArray());
                userComment = Encoding.Unicode.GetString(rawComment[8..]);
            }
        }

        Assert.NotNull(userComment);
        // Expected trimmed Japanese company name inside UTF-16LE UserComment JSON.
        Assert.Contains("\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA", userComment);
        Assert.Contains("SMA(20), RSI(14)", userComment);
        // Ensure leading whitespace was trimmed from CompanyName.
        Assert.DoesNotContain("  \u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA", userComment);
    }

    [Fact]
    public void InjectMetadata_WhenPayloadExceedsMaxApp1Size_TruncatesWithoutSplittingSurrogatePairs()
    {
        // Build a string exceeding 65533 bytes made of 2-code-unit surrogate pairs
        var sb = new StringBuilder(90000);
        for (int i = 0; i < 45000; i++)
        {
            sb.Append("\uD83D\uDE00");
        }

        var metadata = new ChartImageMetadata
        {
            Symbol = "TEST",
            DetailedJson = sb.ToString(),
            GeneratedAt = new DateTime(2026, 12, 6, 7, 36, 0, DateTimeKind.Utc)
        };

        var result = JpegMetadataEncoder.InjectMetadata(MinimalValidJpegWithApp0, metadata);

        ushort app1Length = BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(22, 2));
        Assert.True(app1Length <= 65535);

        // Extract and strictly decode Exif UserComment UTF-16LE bytes (throw on any split/orphan surrogate)
        var tiff = result.AsSpan(24 + 6, app1Length - 2 - 6);
        uint ifd0Offset = BinaryPrimitives.ReadUInt32LittleEndian(tiff.Slice(4, 4));
        ushort ifd0Count = BinaryPrimitives.ReadUInt16LittleEndian(tiff.Slice((int)ifd0Offset, 2));
        uint exifIfdOffset = 0;
        for (int i = 0; i < ifd0Count; i++)
        {
            var entry = tiff.Slice((int)ifd0Offset + 2 + i * 12, 12);
            if (BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(0, 2)) == 0x8769)
            {
                exifIfdOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(8, 4));
                break;
            }
        }
        Assert.True(exifIfdOffset > 0);
        ushort exifCount = BinaryPrimitives.ReadUInt16LittleEndian(tiff.Slice((int)exifIfdOffset, 2));
        byte[]? rawComment = null;
        for (int i = 0; i < exifCount; i++)
        {
            var entry = tiff.Slice((int)exifIfdOffset + 2 + i * 12, 12);
            if (BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(0, 2)) == 0x9286)
            {
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(4, 4));
                uint valOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(8, 4));
                rawComment = tiff.Slice((int)valOffset, (int)count).ToArray();
                break;
            }
        }

        Assert.NotNull(rawComment);
        var strictUtf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
        string decodedComment = strictUtf16Le.GetString(rawComment!.AsSpan(8));
        Assert.Contains("TEST", decodedComment);

        // Ensure EncodeUtf16LeBounded never leaves an orphan surrogate on odd char boundaries
        var oddCharBytes = JpegMetadataEncoder.EncodeUtf16LeBounded("A\uD83D\uDE00", 4);
        string decoded = strictUtf16Le.GetString(oddCharBytes);
        Assert.Equal("A", decoded);
    }

    [Fact]
    public void InjectMetadata_NullMetadata_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => JpegMetadataEncoder.InjectMetadata(MinimalValidJpegWithApp0, null!));
    }

    [Fact]
    public void InjectMetadata_WithInvalidJpeg_ReturnsOriginalBytes()
    {
        byte[] invalidBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D];
        var result = JpegMetadataEncoder.InjectMetadata(invalidBytes, new ChartImageMetadata { Symbol = "AAPL" });
        Assert.Equal(invalidBytes, result);
    }
}
