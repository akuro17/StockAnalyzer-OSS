using System;
using System.Text;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Services.Export;
using Xunit;

namespace StockAnalyzer.Core.Tests.Export;

public class PngMetadataEncoderTests
{
    // Minimal valid 1x1 PNG byte array
    private static readonly byte[] MinimalValidPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, // PNG signature
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, // IHDR header
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4, 0x89,
        0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41, 0x54, // IDAT chunk
        0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00, 0x05, 0x00, 0x01,
        0x0D, 0x0A, 0x2D, 0xB4,
        0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, // IEND chunk
        0xAE, 0x42, 0x60, 0x82
    ];

    [Fact]
    public void InjectMetadata_WithValidPng_InjectsItxtChunks()
    {
        // Japanese company name ("Toyota Motor") for UTF-8 PNG iTXt verification.
        const string company = "\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA";
        var metadata = new ChartImageMetadata
        {
            Symbol = "7203",
            CompanyName = company,
            Timeframe = "Daily",
            StartDate = new DateTime(2025, 1, 1),
            EndDate = new DateTime(2026, 8, 20),
            IndicatorsSummary = "SMA(20), RSI(14)",
            GeneratedAt = new DateTime(2026, 8, 20, 11, 0, 0, DateTimeKind.Utc)
        };

        var result = PngMetadataEncoder.InjectMetadata(MinimalValidPng, metadata);

        Assert.NotNull(result);
        Assert.True(result.Length > MinimalValidPng.Length);

        // Verify PNG signature is still intact
        Assert.Equal(0x89, result[0]);
        Assert.Equal(0x50, result[1]);
        Assert.Equal(0x4E, result[2]);
        Assert.Equal(0x47, result[3]);

        // Verify iTXt text contains Japanese and Symbol
        var resultText = Encoding.UTF8.GetString(result);
        Assert.Contains("7203", resultText);
        // Expected UTF-8 Japanese company name inside PNG iTXt payload.
        Assert.Contains("\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA", resultText);
        Assert.Contains("Daily", resultText);
        Assert.Contains("SMA(20), RSI(14)", resultText);
        Assert.Contains("iTXt", resultText);
    }

    [Fact]
    public void InjectMetadata_WithInvalidPng_ReturnsOriginalBytes()
    {
        byte[] invalidBytes = [1, 2, 3, 4, 5];
        var metadata = new ChartImageMetadata { Symbol = "AAPL" };

        var result = PngMetadataEncoder.InjectMetadata(invalidBytes, metadata);

        Assert.Equal(invalidBytes, result);
    }

    [Fact]
    public void InjectMetadata_TrimsTrailingWhitespaceFromCompanyName()
    {
        var metadata = new ChartImageMetadata
        {
            Symbol = "8306-T",
            CompanyName = "  MITSUBISHI UFJ FINANCIAL GROUP   ",
            GeneratedAt = new DateTime(2026, 12, 6, 7, 36, 0, DateTimeKind.Utc)
        };

        var result = PngMetadataEncoder.InjectMetadata(MinimalValidPng, metadata);
        var resultText = Encoding.UTF8.GetString(result);

        Assert.Contains("StockAnalyzer Chart - 8306-T (MITSUBISHI UFJ FINANCIAL GROUP)", resultText);
        Assert.DoesNotContain("MITSUBISHI UFJ FINANCIAL GROUP ", resultText);
    }

    [Theory]
    [InlineData(0xFFFFFFF4u)] // (int)(12 + 0xFFFFFFF4) == 0 -> infinite loop before fix
    [InlineData(0x80000000u)] // negative nextOffset when cast to signed int
    [InlineData(0x7FFFFFFFu)] // integer overflow beyond stream length
    public void InjectMetadata_WithOverflowingChunkLength_ReturnsOriginalBytesSafely(uint maliciousChunkLength)
    {
        var forged = new byte[MinimalValidPng.Length];
        Buffer.BlockCopy(MinimalValidPng, 0, forged, 0, MinimalValidPng.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(forged.AsSpan(8, 4), maliciousChunkLength);

        var result = PngMetadataEncoder.InjectMetadata(forged, new ChartImageMetadata { Symbol = "AAPL" });

        Assert.Equal(forged, result);
    }

    [Fact]
    public void InjectMetadata_NullMetadata_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => PngMetadataEncoder.InjectMetadata(MinimalValidPng, null!));
    }
}
