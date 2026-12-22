using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Core.Tests.Drawing;

public sealed class SafeSvgValidatorTests
{
    [Fact]
    public void Validate_AllowsSafeDeclarativeSvgAndGradients()
    {
        const string safeSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
              <defs>
                <linearGradient id="g1" x1="0" y1="0" x2="1" y2="1">
                  <stop offset="0%" stop-color="#00AAFF" />
                  <stop offset="100%" stop-color="#004488" />
                </linearGradient>
              </defs>
              <g fill="none" stroke="black">
                <path d="M 4 32 L 32 4 L 60 32 Z" />
                <circle cx="32" cy="32" r="8" />
              </g>
            </svg>
            """;

        SafeSvgValidationResult result = SafeSvgValidator.Validate(safeSvg);
        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("<!DOCTYPE svg SYSTEM \"http://evil.invalid/x.dtd\"><svg></svg>", SafeSvgValidator.InvalidXmlOrDtdCode)]
    [InlineData("<svg><script>alert(1)</script></svg>", SafeSvgValidator.DisallowedElementCode)]
    [InlineData("<svg><foreignObject width=\"10\" height=\"10\"></foreignObject></svg>", SafeSvgValidator.DisallowedElementCode)]
    [InlineData("<svg><image href=\"https://evil.example/a.png\" /></svg>", SafeSvgValidator.DisallowedElementCode)]
    [InlineData("<svg><use href=\"#x\" /></svg>", SafeSvgValidator.DisallowedElementCode)]
    [InlineData("<svg><path d=\"M 0 0 L 10 10\" onclick=\"alert(1)\" /></svg>", SafeSvgValidator.DisallowedAttributeCode)]
    [InlineData("<svg><path d=\"M 0 0 L 10 10\" fill=\"url(https://evil.example/a)\" /></svg>", SafeSvgValidator.DisallowedAttributeCode)]
    [InlineData("<html><body>not svg</body></html>", SafeSvgValidator.InvalidRootCode)]
    public void Validate_RejectsUnsafeElementsDtdScriptsAndExternalUrls(string svg, string expectedCode)
    {
        SafeSvgValidationResult result = SafeSvgValidator.Validate(svg);
        Assert.False(result.IsValid);
        Assert.Equal(expectedCode, result.ErrorCode);
    }

    [Fact]
    public void Validate_RejectsPayloadOver256KiB()
    {
        string oversized = "<svg><path d=\"" + new string('M', TransformedGroupLimits.MaxSvgBytes) + "\" /></svg>";
        SafeSvgValidationResult result = SafeSvgValidator.Validate(oversized);
        Assert.False(result.IsValid);
        Assert.Equal(SafeSvgValidator.SvgSizeExceededCode, result.ErrorCode);
    }
}
