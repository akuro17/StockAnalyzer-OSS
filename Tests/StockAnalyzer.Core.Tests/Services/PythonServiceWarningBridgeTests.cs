using System;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class PythonServiceWarningBridgeTests
{
    [Theory]
    [InlineData("SA_WARN:YAHOO_RATE_LIMIT:AAPL:HTTP 429 Too Many Requests", "YAHOO_RATE_LIMIT", "AAPL", "HTTP 429 Too Many Requests")]
    [InlineData("   SA_WARN:YAHOO_TIMEOUT:7203-T:Request timed out after 20s", "YAHOO_TIMEOUT", "7203-T", "Request timed out after 20s")]
    [InlineData("SA_WARN:YAHOO_EMPTY_AFTER_RETRY:^GSPC:Yahoo Finance returned empty data", "YAHOO_EMPTY_AFTER_RETRY", "^GSPC", "Yahoo Finance returned empty data")]
    public void TryParseSaWarn_ParsesKnownCodesAndLeadingWhitespace(
        string line,
        string expectedCode,
        string expectedSymbol,
        string expectedMessage)
    {
        bool parsed = PythonService.TryParseSaWarn(line.AsSpan(), out var code, out var symbol, out var message);

        Assert.True(parsed);
        Assert.Equal(expectedCode, code.ToString());
        Assert.Equal(expectedSymbol, symbol.ToString());
        Assert.Equal(expectedMessage, message.ToString());
    }

    [Fact]
    public void TryParseSaWarn_PreservesColonsInsideMessage()
    {
        const string line = "SA_WARN:YAHOO_RATE_LIMIT:7203-T:HTTP 429: retry-after: 60s";

        bool parsed = PythonService.TryParseSaWarn(line.AsSpan(), out var code, out var symbol, out var message);

        Assert.True(parsed);
        Assert.Equal("YAHOO_RATE_LIMIT", code.ToString());
        Assert.Equal("7203-T", symbol.ToString());
        Assert.Equal("HTTP 429: retry-after: 60s", message.ToString());
    }

    [Fact]
    public void TryParseSaWarn_TruncatesHugeMessageTo512Chars()
    {
        string longDetail = new('x', 900);
        string line = $"SA_WARN:YAHOO_RATE_LIMIT:NVDA:{longDetail}";

        bool parsed = PythonService.TryParseSaWarn(line.AsSpan(), out var code, out var symbol, out var message);

        Assert.True(parsed);
        Assert.Equal("YAHOO_RATE_LIMIT", code.ToString());
        Assert.Equal("NVDA", symbol.ToString());
        Assert.Equal(512, message.Length);
        Assert.Equal(longDetail.Substring(0, 512), message.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("2026-12-14 [INFO] normal line")]
    [InlineData("SA_WARN:")]
    [InlineData("SA_WARN:YAHOO_RATE_LIMIT")]
    [InlineData("SA_WARN:YAHOO_RATE_LIMIT:AAPL")]
    [InlineData("SA_WARN::AAPL:missing code")]
    [InlineData("SA_WARN:YAHOO_RATE_LIMIT::missing symbol")]
    [InlineData("SA_WARN:YAHOO_RATE_LIMIT:   :whitespace symbol")]
    [InlineData("SA_WARN:UNKNOWN_CODE:AAPL:some message")]
    [InlineData("prefix SA_WARN:YAHOO_RATE_LIMIT:AAPL:not at line start")]
    public void TryParseSaWarn_RejectsMalformedOrUnknownLinesWithoutThrowing(string line)
    {
        bool parsed = PythonService.TryParseSaWarn(line.AsSpan(), out var code, out var symbol, out var message);

        Assert.False(parsed);
        Assert.True(code.IsEmpty);
        Assert.True(symbol.IsEmpty);
        Assert.True(message.IsEmpty);
    }
}
