#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Tests.Services;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Calculator;

[Collection("ChildProcess")]
[Trait(TestTraits.CategoryKey, TestTraits.Slow)]
public sealed class IndicatorGoldenComparisonTests
{
    private static readonly TimeSpan FixtureWatchdog = TimeSpan.FromMinutes(2);
    private readonly ITestOutputHelper _output;

    public IndicatorGoldenComparisonTests(ITestOutputHelper output) => _output = output;

    [ChildProcessFact]
    public async Task ComparisonAndCliBoundaryFixturesPassWithoutFullGeneration()
    {
        string fixture = IndicatorGoldenProcess.ResolveAsset("test_indicator_golden_comparison.py");
        string raw = await IndicatorGoldenProcess.RunAsync(_output, fixture, FixtureWatchdog);
        Assert.Contains("indicator golden comparison fixtures: OK", raw, StringComparison.Ordinal);
    }
}

public sealed class IndicatorGoldenProvenanceTests
{
    private const string Reference = "indicator_golden_cases.json";
    private const string Generator = "compute_indicator_golden.py";
    private const string Remedy = "Regenerate " + Reference + " with " + Generator;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    [Fact]
    public void CommittedMetadataMatchesGeneratorWithoutRunningPython()
        => Verify(ReadAsset(Generator), ReadAsset(Reference));

    private static byte[] ReadAsset(string name)
    {
        try { return File.ReadAllBytes(IndicatorGoldenProcess.ResolveAsset(name)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new InvalidDataException($"{Remedy}: cannot read {name}: {e.Message}", e);
        }
    }

    private static string ScriptHash(ReadOnlySpan<byte> source)
    {
        byte[] normalized = new byte[source.Length];
        int length = 0;
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] == '\r' && i + 1 < source.Length && source[i + 1] == '\n') i++;
            normalized[length++] = source[i];
        }
        return Convert.ToHexString(SHA256.HashData(normalized.AsSpan(0, length))).ToLowerInvariant();
    }

    private static void Verify(ReadOnlySpan<byte> source, ReadOnlyMemory<byte> reference)
    {
        try
        {
            // JsonDocument defers decoding string values. Reject invalid UTF-8 even outside the metadata.
            StrictUtf8.GetCharCount(reference.Span);
            using var doc = JsonDocument.Parse(reference);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{Remedy}: root must be an object.");
            JsonElement version = Unique(root, "caseVersion");
            if (version.ValueKind != JsonValueKind.Number || version.GetRawText() != "1")
                throw new InvalidDataException($"{Remedy}: caseVersion must be the JSON integer 1.");
            JsonElement digest = Unique(root, "scriptSha256");
            if (digest.ValueKind != JsonValueKind.String || digest.GetString() is not { Length: 64 } hash ||
                hash.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
                throw new InvalidDataException($"{Remedy}: scriptSha256 must contain 64 lowercase hexadecimal digits.");
            if (hash != ScriptHash(source))
                throw new InvalidDataException($"{Remedy}: scriptSha256 does not match the normalized generator.");
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            throw new InvalidDataException($"{Remedy}: malformed reference JSON: {e.Message}", e);
        }
    }

    private static JsonElement Unique(JsonElement root, string key)
    {
        JsonElement found = default;
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!property.NameEquals(key)) continue;
            if (found.ValueKind != JsonValueKind.Undefined)
                throw new InvalidDataException($"{Remedy}: duplicate {key}.");
            found = property.Value;
        }
        return found.ValueKind != JsonValueKind.Undefined ? found :
            throw new InvalidDataException($"{Remedy}: missing {key}.");
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("610D0A620D0A", "610A620A")]
    [InlineData("610A620A", "610A620A")]
    [InlineData("610D620D", "610D620D")]
    [InlineData("EFBBBF000D0D0A09200DFF", "EFBBBF000D0A09200DFF")]
    public void NormalizesOnlyOriginalCrLfPairs(string inputHex, string expectedHex)
    {
        byte[] input = Convert.FromHexString(inputHex);
        string expected = Convert.ToHexString(SHA256.HashData(Convert.FromHexString(expectedHex))).ToLowerInvariant();
        Verify(input, Encoding.UTF8.GetBytes($$"""{"scriptSha256":"{{expected}}","caseVersion":1}"""));
        Assert.Equal(inputHex, Convert.ToHexString(input));
    }

    [Fact]
    public void OneByteMutationInvalidatesMetadata()
    {
        byte[] reference = Encoding.UTF8.GetBytes($$"""{"scriptSha256":"{{ScriptHash("a"u8)}}","caseVersion":1}""");
        Verify("a"u8, reference);
        var ex = Assert.Throws<InvalidDataException>(() => Verify("b"u8, reference));
        Assert.Contains(Remedy + ": scriptSha256 does not match", ex.Message);
    }

    [Theory]
    [InlineData("", "malformed")]
    [InlineData("{", "malformed")]
    [InlineData("[]", "root")]
    [InlineData("{}", "missing caseVersion")]
    [InlineData("""{"caseVersion":1}""", "missing scriptSha256")]
    [InlineData("""{"caseVersion":1,"case\u0056ersion":1}""", "duplicate caseVersion")]
    [InlineData("""{"caseVersion":1,"scriptSha256":null,"scriptSha256":null}""", "duplicate scriptSha256")]
    [InlineData("""{"caseVersion":null}""", "caseVersion must")]
    [InlineData("""{"caseVersion":"1"}""", "caseVersion must")]
    [InlineData("""{"caseVersion":true}""", "caseVersion must")]
    [InlineData("""{"caseVersion":1.0}""", "caseVersion must")]
    [InlineData("""{"caseVersion":1e0}""", "caseVersion must")]
    [InlineData("""{"caseVersion":2}""", "caseVersion must")]
    [InlineData("""{"caseVersion":1,"scriptSha256":null}""", "scriptSha256 must")]
    [InlineData("""{"caseVersion":1,"scriptSha256":1}""", "scriptSha256 must")]
    [InlineData("""{"caseVersion":1,"scriptSha256":"abc"}""", "scriptSha256 must")]
    [InlineData("""{"caseVersion":1,"scriptSha256":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"}""", "scriptSha256 must")]
    [InlineData("""{"caseVersion":1,"scriptSha256":"000000000000000000000000000000000000000000000000000000000000000g"}""", "scriptSha256 must")]
    public void RejectsInvalidMetadataWithActionAndReason(string json, string reason)
    {
        var ex = Assert.Throws<InvalidDataException>(() => Verify([], Encoding.UTF8.GetBytes(json)));
        Assert.Contains(Remedy + ": " + reason, ex.Message);
    }

    [Fact]
    public void RejectsMalformedUtf8OutsideMetadata()
    {
        byte[] bytes = """{"unrelated":"x"}"""u8.ToArray();
        bytes[^3] = 0xff;
        var ex = Assert.Throws<InvalidDataException>(() => Verify([], bytes));
        Assert.Contains(Remedy + ": malformed", ex.Message);
    }

    [Theory]
    [InlineData("nonexistent-indicator-golden-source.py")]
    [InlineData(".")]
    public void RejectsMissingOrUnreadableAssets(string name)
    {
        var ex = Assert.Throws<InvalidDataException>(() => ReadAsset(name));
        Assert.Contains($"{Remedy}: cannot read {name}", ex.Message);
    }
}
