using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// Characterisation of the existing token-based import for broker files (CP932 bytes, numeric quantity/price columns), which pins the
/// assumptions behind the column-aware import options (run 1 / task 1.1 of the 100-knocks plan).
/// </summary>
public class TickerImportColumnModeTests
{
    private const int Cp932CodePage = 932;

    // Broker-style text with Japanese header and name columns, written as Unicode escapes (the code stays English-only; the bytes the test encodes are unchanged).
    // Header: symbol code, name, market. Rows: Toyota and Sony on the Tokyo exchange (four-digit codes) and Apple on NASDAQ.
    private const string BrokerFileWithJapaneseColumns =
        "\u9298\u67C4\u30B3\u30FC\u30C9,\u9298\u67C4\u540D,\u5E02\u5834\n7203,\u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA,\u6771\u8A3C\n6758,\u30BD\u30CB\u30FC\u30B0\u30EB\u30FC\u30D7,\u6771\u8A3C\nAAPL,\u30A2\u30C3\u30D7\u30EB,NASDAQ\n";

    // Header: code, name. One row: Toyota (four-digit code).
    private const string ShortBrokerFile = "\u30B3\u30FC\u30C9,\u540D\u79F0\n7203,\u30C8\u30E8\u30BF\n";

    private readonly TickerImportService _service = new();

    private static byte[] Cp932(string text)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(Cp932CodePage).GetBytes(text);
    }

    // ---- characterisation of the EXISTING 2-argument path (must stay green and unmodified) ----

    [Fact]
    public async Task Existing_Cp932File_KeepsAsciiTickersAndRejectsJapaneseTokens()
    {
        // Header and name columns are Japanese; the code column is ASCII. Trail bytes of double-byte characters fall in the ASCII range.
        byte[] bytes = Cp932(BrokerFileWithJapaneseColumns);
        using var stream = new MemoryStream(bytes);

        var result = await _service.ImportTickersAsync(stream);

        Assert.Contains("7203-T", result);
        Assert.Contains("6758-T", result);
        Assert.Contains("AAPL", result);
        Assert.Contains("NASDAQ", result); // a market column that happens to be a valid token is also taken: the reason for column mode
    }

    [Fact]
    public async Task Existing_NumericQuantityColumn_IsImportedAsFourDigitCode()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("7203,Toyota,1000,2500\n"));

        var result = await _service.ImportTickersAsync(stream);

        Assert.Contains("7203-T", result);
        Assert.Contains("1000-T", result);  // false positive of the token scanner
        Assert.Contains("2500-T", result);  // false positive of the token scanner
    }

    // ---- options-based import ----

    private static MemoryStream Utf8(string text) => new(new UTF8Encoding(false).GetBytes(text));

    private static TickerImportOptions Csv(int index, bool skipHeader = false) => new(skipHeader, index, ',');

    [Fact]
    public async Task Options_ColumnMode_ReadsOnlyTheSymbolColumn()
    {
        using var stream = Utf8("7203,Toyota,1000,2500\n6758,Sony,200,3000\n");

        var result = await _service.ImportTickersAsync(stream, Csv(0));

        Assert.Equal(new[] { "7203-T", "6758-T" }, result);
    }

    [Fact]
    public async Task Options_Cp932File_WithHeaderSkipAndColumn_ImportsOnlyCodes()
    {
        byte[] bytes = Cp932(BrokerFileWithJapaneseColumns);
        using var stream = new MemoryStream(bytes);

        var result = await _service.ImportTickersAsync(stream, Csv(0, skipHeader: true));

        Assert.Equal(new[] { "7203-T", "6758-T", "AAPL" }, result);
    }

    [Fact]
    public async Task Options_SkipHeaderRow_SkipsFirstNonBlankLineOnly()
    {
        using var stream = Utf8("\n  \nCODE,NAME\n7203,Toyota\n9984,SoftBank\n");

        var result = await _service.ImportTickersAsync(stream, Csv(0, skipHeader: true));

        Assert.Equal(new[] { "7203-T", "9984-T" }, result);
    }

    [Fact]
    public async Task Options_HeaderSkippedAlsoInTokenMode()
    {
        using var stream = Utf8("AAPL MSFT\nTSLA\n");

        var result = await _service.ImportTickersAsync(stream, new TickerImportOptions(SkipHeaderRow: true));

        Assert.Equal(new[] { "TSLA" }, result);
    }

    [Fact]
    public async Task Options_Default_EqualsLegacyResult()
    {
        const string content = "AAPL, MSFT\tTSLA GOOG\n7203\n6758.T\nBRK.B\n\nbad$symbol\n";
        using var legacyStream = Utf8(content);
        using var optionsStream = Utf8(content);

        var legacy = await _service.ImportTickersAsync(legacyStream);
        var viaOptions = await _service.ImportTickersAsync(optionsStream, TickerImportOptions.Default);

        Assert.Equal(legacy, viaOptions);
    }

    [Fact]
    public async Task Options_QuotedFieldContainingDelimiter_KeepsColumnsAligned()
    {
        using var stream = Utf8("\"Toyota, Inc\",7203\n\"say \"\"hi\"\"\",6758\n");

        var result = await _service.ImportTickersAsync(stream, Csv(1));

        Assert.Equal(new[] { "7203-T", "6758-T" }, result);
    }

    [Fact]
    public async Task Options_QuotedSymbolField_IsUnquotedAndTrimmed()
    {
        using var stream = Utf8("\" 7203 \",Toyota\n");

        var result = await _service.ImportTickersAsync(stream, Csv(0));

        Assert.Equal(new[] { "7203-T" }, result);
    }

    [Fact]
    public async Task Options_UnterminatedQuote_SkipsRowAndContinues()
    {
        using var stream = Utf8("\"7203,Toyota\n6758,Sony\n");

        var result = await _service.ImportTickersAsync(stream, Csv(0));

        Assert.Equal(new[] { "6758-T" }, result);
    }

    [Fact]
    public async Task Options_TextAfterClosingQuote_SkipsRow()
    {
        using var stream = Utf8("\"x\"y,7203\nA,6758\n");

        var result = await _service.ImportTickersAsync(stream, Csv(1));

        Assert.Equal(new[] { "6758-T" }, result);
    }

    [Fact]
    public async Task Options_ShortRows_AreSkipped()
    {
        using var stream = Utf8("7203\nA,6758\n,9984\n");

        var result = await _service.ImportTickersAsync(stream, Csv(1));

        Assert.Equal(new[] { "6758-T", "9984-T" }, result);
    }

    [Fact]
    public async Task Options_IndexBeyondEveryRow_ReturnsEmpty()
    {
        using var stream = Utf8("7203,Toyota\n6758,Sony\n");

        var result = await _service.ImportTickersAsync(stream, Csv(5));

        Assert.Empty(result);
    }

    [Fact]
    public async Task Options_EmptyStream_ReturnsEmpty()
    {
        using var stream = new MemoryStream();

        Assert.Empty(await _service.ImportTickersAsync(stream, Csv(0)));
        Assert.Empty(await _service.ImportTickersAsync(stream, TickerImportOptions.Default));
    }

    [Fact]
    public async Task Options_Tsv_UsesTabDelimiter()
    {
        using var stream = Utf8("code\tname\n7203\tToyota Motor\n");

        var result = await _service.ImportTickersAsync(stream, new TickerImportOptions(true, 0, '\t'));

        Assert.Equal(new[] { "7203-T" }, result);
    }

    [Fact]
    public async Task Options_Utf8Bom_IsHonoured()
    {
        byte[] body = new UTF8Encoding(false).GetBytes("7203,Toyota\n");
        using var stream = new MemoryStream(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray());

        var result = await _service.ImportTickersAsync(stream, Csv(0));

        Assert.Equal(new[] { "7203-T" }, result);
    }

    [Fact]
    public async Task Options_SymbolVariantsInColumn_CollapseToOneTicker()
    {
        using var stream = Utf8("7203,a\n7203.T,b\n7203-T,c\n7203,d\n");

        var result = await _service.ImportTickersAsync(stream, Csv(0));

        Assert.Equal(new[] { "7203-T" }, result);
    }

    [Fact]
    public async Task Options_NonSeekableStream_IsSupported()
    {
        using var stream = new NonSeekableStream(Cp932(ShortBrokerFile));

        var result = await _service.ImportTickersAsync(stream, Csv(0, skipHeader: true));

        Assert.Equal(new[] { "7203-T" }, result);
    }

    [Fact]
    public async Task Options_StreamOverCeiling_IsRejected_ForColumnAndDefaultOptions()
    {
        foreach (var options in new[] { Csv(0), TickerImportOptions.Default })
        {
            using var stream = new RepeatingStream((byte)' ', TickerImportLimits.MaxImportBytes + 1);
            await Assert.ThrowsAsync<InvalidDataException>(() => _service.ImportTickersAsync(stream, options));
        }
    }

    [Fact]
    public async Task Options_StreamExactlyAtCeiling_IsAccepted()
    {
        using var stream = new RepeatingStream((byte)' ', TickerImportLimits.MaxImportBytes);

        var result = await _service.ImportTickersAsync(stream, TickerImportOptions.Default);

        Assert.Empty(result);
    }

    [Fact]
    public void Limits_MaxImportBytes_Is16MiB()
    {
        Assert.Equal(16L * 1024 * 1024, TickerImportLimits.MaxImportBytes);
    }

    [Fact]
    public async Task Options_CancelledToken_Throws()
    {
        using var stream = Utf8("7203\n");
        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ImportTickersAsync(stream, Csv(0), cts.Token));
    }

    [Fact]
    public async Task Options_TokenCancelledWhileReading_StopsTheReadBeforeTheCeiling()
    {
        using var cts = new System.Threading.CancellationTokenSource();
        var reads = 0;
        using var stream = new RepeatingStream((byte)' ', TickerImportLimits.MaxImportBytes + 1, onRead: () =>
        {
            reads++;
            cts.Cancel();   // the first chunk is read, then the token is cancelled
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ImportTickersAsync(stream, Csv(0), cts.Token));

        Assert.True(reads <= 2, $"The read went on after the cancellation ({reads} reads).");   // not InvalidDataException: the ceiling was never reached
    }

    [Fact]
    public async Task Interface_AnImplementerWithoutTheOptionsOverload_RefusesInsteadOfIgnoringTheOptions()
    {
        // The options overload is a default interface member: an implementer that only knows the two-argument method still compiles and refuses.
        Core.Interfaces.ITickerImportService legacy = new LegacyImportService();
        using var stream = Utf8("7203\n");

        await Assert.ThrowsAsync<NotSupportedException>(() => legacy.ImportTickersAsync(stream, Csv(0)));
        Assert.Equal(new[] { "LEGACY" }, await legacy.ImportTickersAsync(stream));
    }

    private sealed class LegacyImportService : Core.Interfaces.ITickerImportService
    {
        public Task<IReadOnlyList<string>> ImportTickersAsync(Stream stream, System.Threading.CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "LEGACY" });
    }

    // ---- argument validation (before any read) ----

    [Fact]
    public async Task Options_NullArguments_Throw()
    {
        using var stream = Utf8("7203\n");

        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.ImportTickersAsync(null!, TickerImportOptions.Default));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.ImportTickersAsync(stream, null!));
    }

    [Fact]
    public async Task Options_NegativeIndex_Throws()
    {
        using var stream = new ThrowingStream();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _service.ImportTickersAsync(stream, new TickerImportOptions(false, -1, ',')));
    }

    [Fact]
    public async Task Options_IndexWithoutDelimiter_Throws()
    {
        using var stream = new ThrowingStream();

        await Assert.ThrowsAsync<ArgumentException>(() => _service.ImportTickersAsync(stream, new TickerImportOptions(false, 0, null)));
    }

    [Fact]
    public async Task Options_DelimiterWithoutIndex_Throws()
    {
        using var stream = new ThrowingStream();

        await Assert.ThrowsAsync<ArgumentException>(() => _service.ImportTickersAsync(stream, new TickerImportOptions(false, null, ',')));
    }

    [Theory]
    [InlineData('\r')]
    [InlineData('\n')]
    [InlineData('"')]
    public async Task Options_ForbiddenDelimiter_ThrowsBeforeReading(char delimiter)
    {
        using var stream = new ThrowingStream();

        await Assert.ThrowsAsync<ArgumentException>(() => _service.ImportTickersAsync(stream, new TickerImportOptions(false, 0, delimiter)));
    }

    [Fact]
    public async Task Options_AllowedUnusualDelimiters_Work()
    {
        using var semicolon = Utf8("7203;Toyota\n");
        using var space = Utf8("6758 Sony\n");

        Assert.Equal(new[] { "7203-T" }, await _service.ImportTickersAsync(semicolon, new TickerImportOptions(false, 0, ';')));
        Assert.Equal(new[] { "6758-T" }, await _service.ImportTickersAsync(space, new TickerImportOptions(false, 0, ' ')));
    }

    private sealed class NonSeekableStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class RepeatingStream(byte value, long length, Action? onRead = null) : Stream
    {
        private long _remaining = length;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            onRead?.Invoke();
            int n = (int)Math.Min(count, _remaining);
            Array.Fill(buffer, value, offset, n);
            _remaining -= n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ThrowingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("The stream must not be read when the options are invalid.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
