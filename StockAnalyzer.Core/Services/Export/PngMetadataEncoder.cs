using System;
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Text;
using StockAnalyzer.Core.Models.Export;

namespace StockAnalyzer.Core.Services.Export;

/// <summary>
/// Injects standard PNG metadata chunks (iTXt / tEXt) into PNG image byte streams.
/// Enables embedding UTF-8 metadata (Symbol, Company, Timeframe, Indicators, Timestamp, Style, StyleHash, DataAsOf) without external dependencies.
/// </summary>
public static class PngMetadataEncoder
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = InitializeCrcTable();

    private static uint[] InitializeCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int j = 0; j < 8; j++)
            {
                if ((c & 1) != 0)
                {
                    c = 0xEDB88320 ^ (c >> 1);
                }
                else
                {
                    c >>= 1;
                }
            }
            table[i] = c;
        }
        return table;
    }

    private static uint CalculateCrc(ReadOnlySpan<byte> typeAndData)
    {
        uint c = 0xFFFFFFFF;
        for (int i = 0; i < typeAndData.Length; i++)
        {
            c = CrcTable[(c ^ typeAndData[i]) & 0xFF] ^ (c >> 8);
        }
        return c ^ 0xFFFFFFFF;
    }

    /// <summary>
    /// Injects metadata into the provided PNG byte array.
    /// If the input is not a valid PNG, returns the original bytes unchanged.
    /// </summary>
    public static byte[] InjectMetadata(ReadOnlySpan<byte> pngBytes, ChartImageMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        if (pngBytes.Length < 8 || !pngBytes[..8].SequenceEqual(PngSignature))
        {
            return pngBytes.ToArray();
        }

        var keyValues = ChartImageMetadataFormatter.BuildEntries(metadata);

        // Find IEND chunk position
        int iendOffset = -1;
        int offset = 8;
        while (offset + 12 <= pngBytes.Length)
        {
            uint chunkLength = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.Slice(offset, 4));
            var chunkType = Encoding.ASCII.GetString(pngBytes.Slice(offset + 4, 4));

            if (chunkType == "IEND")
            {
                iendOffset = offset;
                break;
            }

            long nextOffset = (long)offset + 12L + chunkLength;
            if (nextOffset <= offset || nextOffset > pngBytes.Length)
            {
                break;
            }

            offset = (int)nextOffset;
        }

        if (iendOffset < 0)
        {
            return pngBytes.ToArray();
        }

        using var ms = new MemoryStream(pngBytes.Length + 1024);
        // Write up to IEND
        ms.Write(pngBytes[..iendOffset]);

        // Write iTXt chunks for each metadata item
        foreach (var (key, value) in keyValues)
        {
            WriteItxtChunk(ms, key, value);
        }

        // Write remaining bytes (IEND chunk)
        ms.Write(pngBytes[iendOffset..]);

        return ms.ToArray();
    }

    /// <summary>
    /// Reads uncompressed UTF-8 <c>iTXt</c> metadata chunks from a PNG byte stream.
    /// Returns an empty dictionary when the input is not a valid PNG or contains no uncompressed <c>iTXt</c> chunks.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ReadItxtMetadata(ReadOnlySpan<byte> pngBytes)
    {
        if (pngBytes.Length < 8 || !pngBytes[..8].SequenceEqual(PngSignature))
        {
            return FrozenDictionary<string, string>.Empty;
        }

        Dictionary<string, string>? result = null;
        int offset = 8;
        while (offset + 12 <= pngBytes.Length)
        {
            uint chunkLength = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.Slice(offset, 4));
            long nextOffset = (long)offset + 12L + chunkLength;
            if (nextOffset <= offset || nextOffset > pngBytes.Length)
            {
                break;
            }

            ReadOnlySpan<byte> typeSpan = pngBytes.Slice(offset + 4, 4);
            if (typeSpan[0] == (byte)'I' && typeSpan[1] == (byte)'E' && typeSpan[2] == (byte)'N' && typeSpan[3] == (byte)'D')
            {
                break;
            }

            if (typeSpan[0] == (byte)'i' && typeSpan[1] == (byte)'T' && typeSpan[2] == (byte)'X' && typeSpan[3] == (byte)'t')
            {
                ReadOnlySpan<byte> data = pngBytes.Slice(offset + 8, (int)chunkLength);
                if (TryParseUncompressedItxt(data, out string key, out string value))
                {
                    result ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    result[key] = value;
                }
            }

            offset = (int)nextOffset;
        }

        return result ?? (IReadOnlyDictionary<string, string>)FrozenDictionary<string, string>.Empty;
    }

    private static bool TryParseUncompressedItxt(ReadOnlySpan<byte> data, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;

        int keyEnd = data.IndexOf((byte)0x00);
        if (keyEnd <= 0 || keyEnd + 4 >= data.Length)
        {
            return false;
        }

        byte compressionFlag = data[keyEnd + 1];
        byte compressionMethod = data[keyEnd + 2];
        if (compressionFlag != 0 || compressionMethod != 0)
        {
            return false;
        }

        int pos = keyEnd + 3;
        int langEndRel = data[pos..].IndexOf((byte)0x00);
        if (langEndRel < 0)
        {
            return false;
        }

        pos += langEndRel + 1;
        int transEndRel = data[pos..].IndexOf((byte)0x00);
        if (transEndRel < 0)
        {
            return false;
        }

        pos += transEndRel + 1;
        key = Encoding.Latin1.GetString(data[..keyEnd]);
        value = Encoding.UTF8.GetString(data[pos..]);
        return true;
    }

    private static void WriteItxtChunk(Stream stream, string keyword, string text)
    {
        // iTXt Chunk layout:
        // Keyword (1-79 bytes Latin-1) + 0x00
        // Compression Flag (0 = uncompressed)
        // Compression Method (0)
        // Language Tag ("") + 0x00
        // Translated Keyword ("") + 0x00
        // Text (UTF-8)

        var keyBytes = Encoding.ASCII.GetBytes(keyword);
        var textBytes = Encoding.UTF8.GetBytes(text);

        int dataLength = keyBytes.Length + 1 + 1 + 1 + 1 + 1 + textBytes.Length;
        var typeAndData = new byte[4 + dataLength];

        // Type "iTXt"
        typeAndData[0] = 0x69; // 'i'
        typeAndData[1] = 0x54; // 'T'
        typeAndData[2] = 0x58; // 'X'
        typeAndData[3] = 0x74; // 't'

        int pos = 4;
        Buffer.BlockCopy(keyBytes, 0, typeAndData, pos, keyBytes.Length);
        pos += keyBytes.Length;
        typeAndData[pos++] = 0x00; // Null separator for keyword

        typeAndData[pos++] = 0x00; // Uncompressed flag
        typeAndData[pos++] = 0x00; // Compression method

        typeAndData[pos++] = 0x00; // Null separator for empty language tag
        typeAndData[pos++] = 0x00; // Null separator for empty translated keyword

        Buffer.BlockCopy(textBytes, 0, typeAndData, pos, textBytes.Length);

        // Write Length (4 bytes big-endian)
        Span<byte> lengthBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lengthBytes, (uint)dataLength);
        stream.Write(lengthBytes);

        // Write Type + Data
        stream.Write(typeAndData);

        // Write CRC (4 bytes big-endian)
        uint crc = CalculateCrc(typeAndData);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }
}
