using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.ReadOnly;
using ReadState = StockAnalyzer.McpServer.Tools.ImageSavedDrawings.SavedStylesReadState;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Tests.McpServer;

public sealed class SavedObjectParityTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false, null, null, "Off", false, null)]
    [InlineData(false, false, null, "Off", false, null)]
    [InlineData(false, true, null, "LegacyFixedFive", false, null)]
    [InlineData(false, null, false, null, false, "strictObjectParity")]
    [InlineData(false, false, false, null, false, "strictObjectParity")]
    [InlineData(false, true, false, null, false, "strictObjectParity")]
    [InlineData(false, null, true, null, false, "strictObjectParity")]
    [InlineData(false, false, true, null, false, "strictObjectParity")]
    [InlineData(false, true, true, null, false, "strictObjectParity")]
    [InlineData(true, null, null, "SavedStyles", false, null)]
    [InlineData(true, false, null, null, false, "includeSavedDrawings")]
    [InlineData(true, true, null, "SavedStyles", false, null)]
    [InlineData(true, null, false, "SavedStyles", false, null)]
    [InlineData(true, false, false, null, false, "includeSavedDrawings")]
    [InlineData(true, true, false, "SavedStyles", false, null)]
    [InlineData(true, null, true, "SavedStyles", true, null)]
    [InlineData(true, false, true, null, false, "includeSavedDrawings")]
    [InlineData(true, true, true, "SavedStyles", true, null)]
    public void InternalSelectionPreservesLegacyAndRejectsExplicitConflicts(bool saved, bool? legacy,
        bool? strict, string? expected, bool expectedStrict, string? refusedArgument)
    {
        foreach (bool writeNull in new[] { false, true })
        {
            var args = new JsonObject();
            if (saved)
                args["objectRendering"] = "SavedStyles";
            else if (writeNull)
                args["objectRendering"] = null;
            if (legacy.HasValue)
                args["includeSavedDrawings"] = legacy.Value;
            else if (writeNull)
                args["includeSavedDrawings"] = null;
            if (strict.HasValue)
                args["strictObjectParity"] = strict.Value;
            else if (writeNull)
                args["strictObjectParity"] = null;
            using var doc = JsonDocument.Parse(args.ToJsonString());
            if (expected is not null)
            {
                var selection = ChartImageToolSupport.ResolveSavedObjectImageSelection(doc.RootElement);
                Assert.Equal(expected, selection.Mode.ToString());
                Assert.Equal(expectedStrict, selection.StrictObjectParity);
            }
            else
            {
                AssertRefused(doc.RootElement, refusedArgument!);
            }
        }

        if (!saved && !legacy.HasValue && !strict.HasValue)
        {
            foreach (var (json, argument) in new[]
            {
                ("""{"objectRendering":"savedstyles"}""", "objectRendering"),
                ("""{"objectRendering":0}""", "objectRendering"),
                ("""{"includeSavedDrawings":"true"}""", "includeSavedDrawings"),
                ("""{"objectRendering":"SavedStyles","strictObjectParity":"false"}""", "strictObjectParity"),
            })
            {
                using var malformed = JsonDocument.Parse(json);
                AssertRefused(malformed.RootElement, argument);
            }

            var assembly = typeof(ChartImageToolSupport).Assembly;
            output.WriteLine($"CoreCLR={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; PID={System.Environment.ProcessId}; MCP MVID={assembly.ManifestModule.ModuleVersionId}; MCP SHA={System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(assembly.Location)))}");
        }
        output.WriteLine($"saved={saved}; legacy={legacy}; strict={strict}; expected={expected?.ToString() ?? "INVALID_ARGUMENT"}; argument={refusedArgument}; omission/null equivalent");
    }

    [Fact]
    public void SourceClassification_SeparatesNotFoundLegacyAndExistingUnavailableFromReadFailures()
    {
        var owner = new DrawingDocumentKey("AAPL", TimeframeType.Daily);
        var missing = ImageSavedDrawings.ClassifySavedStylesRead(new(DrawingDocumentReadStatus.NotFound), owner);
        var legacy = ImageSavedDrawings.ClassifySavedStylesRead(new(DrawingDocumentReadStatus.LegacyFormat), owner);
        var noDto = ImageSavedDrawings.ClassifySavedStylesRead(new(DrawingDocumentReadStatus.Read), owner);
        Assert.Equal(ReadState.NotFound, missing.State);
        Assert.Equal(ReadState.LegacyFormat, legacy.State);
        Assert.Equal(ReadState.InvalidReadResult, noDto.State);
        Assert.Null(missing.Context);
        Assert.Null(legacy.Context);
        Assert.Null(noDto.Context);
        Assert.Equal(ReadState.InvalidReadResult, ImageSavedDrawings.ClassifySavedStylesRead(
            new((DrawingDocumentReadStatus)999), owner).State);

        var busy = new DataUnavailableException("synthetic unreadable source", isBusy: true);
        var unsupported = new DataUnavailableException("synthetic unsupported file", isSchemaUnsupported: true);
        foreach (DataUnavailableException actual in new[] { busy, unsupported })
        {
            var refusal = ImageSavedDrawings.ClassifySavedStylesReadFailure(actual);
            Assert.Equal(ReadState.DataUnavailable, refusal.State);
            Assert.Same(actual, refusal.Failure);
            Assert.Null(refusal.Context);
        }
        output.WriteLine("NotFound, LegacyFormat, invalid read, and the original typed DataUnavailable exception stay distinct; no new reader or catch.");
    }

    [Fact]
    public void SourceClassification_PreservesCanonicalOwnerAndExactStandardContextBeforeAnyRawValidation()
    {
        var owner = new DrawingDocumentKey("AAPL", TimeframeType.Daily);
        var std = new DrawingContextState(DrawingContextNames.Standard, [], []);
        var other = new DrawingContextState("OtherContext", [], []);
        var matching = new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion,
            new DrawingDocumentKey("aapl", TimeframeType.Daily), 1, [other, std]);
        var correct = ImageSavedDrawings.ClassifySavedStylesRead(new(DrawingDocumentReadStatus.Read, matching), owner);
        Assert.Equal(ReadState.ReadContextCandidate, correct.State);
        Assert.Equal(std, correct.Context!.Value);

        foreach (var foreign in new[] { new DrawingDocumentKey("MSFT", TimeframeType.Daily), new DrawingDocumentKey("AAPL", TimeframeType.Weekly) })
        {
            var doc = new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion, foreign, 1, [std]);
            var wrongOwner = ImageSavedDrawings.ClassifySavedStylesRead(new(DrawingDocumentReadStatus.Read, doc), owner);
            Assert.Equal(ReadState.OwnerMismatch, wrongOwner.State);
            Assert.Null(wrongOwner.Context);
        }

        foreach (var bad in new[]
        {
            new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion, owner, 1, [std, std]),
            new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion + 1, owner, 1, [std]),
        })
        {
            var refused = ImageSavedDrawings.ClassifySavedStylesRead(new(DrawingDocumentReadStatus.Read, bad), owner);
            Assert.Equal(ReadState.InvalidReadResult, refused.State);
            Assert.Null(refused.Context);
        }
        Assert.Equal(ReadState.InvalidReadResult, ImageSavedDrawings.ClassifySavedStylesRead(
            new(DrawingDocumentReadStatus.NotFound, matching), owner).State);
        var noStandard = new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion, owner, 1, [other]);
        var absent = ImageSavedDrawings.ClassifySavedStylesRead(new(DrawingDocumentReadStatus.Read, noStandard), owner);
        Assert.Equal(ReadState.MissingStandardContext, absent.State);
        Assert.Null(absent.Context);
    }

    [Theory]
    [InlineData("", "absent")]
    [InlineData(",\"objects\":null", "null")]
    [InlineData(",\"objects\":[]", "array")]
    public void SourceClassification_DtoCannotDistinguishThreeRawEmptyRepresentations(string fragment, string rawKind)
    {
        var owner = new DrawingDocumentKey("AAPL", TimeframeType.Daily);
        string input = "{\"contextName\":\"" + DrawingContextNames.Standard + "\",\"layers\":[]" + fragment + "}";
        using var raw = JsonDocument.Parse(input);
        bool present = raw.RootElement.TryGetProperty("objects", out var original);
        Assert.Equal(rawKind, present ? original.ValueKind == JsonValueKind.Array ? "array" : "null" : "absent");
        var typed = JsonSerializer.Deserialize<DrawingContextState>(input, DrawingDocumentJsonOptions.Create());
        Assert.Empty(typed.Objects);
        var doc = new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion, owner, 1, [typed]);
        var state = ImageSavedDrawings.ClassifySavedStylesRead(new(DrawingDocumentReadStatus.Read, doc), owner);
        Assert.Equal(ReadState.ReadContextCandidate, state.State);
        Assert.True(state.Context.HasValue);
        Assert.Empty(state.Context.GetValueOrDefault().Objects);
        output.WriteLine($"Raw objects {rawKind} -> same empty DTO collection; ReadContextCandidate, not verified empty.");
    }

    [Theory]
    [InlineData("contexts", null, true)]
    [InlineData("contexts", "null", true)]
    [InlineData("contexts", "{}", false)]
    [InlineData("layers", null, true)]
    [InlineData("layers", "null", true)]
    [InlineData("layers", "{}", false)]
    [InlineData("objects", null, true)]
    [InlineData("objects", "null", true)]
    [InlineData("objects", "{}", false)]
    public async Task SameOpenV2_RefusesRawMissingNullOrWrongKindBeforeDto(string property, string? raw, bool legacyNormalizes)
    {
        using var fixture = new DrawingReaderFixture();
        var document = JsonNode.Parse(CreateV2Document())!.AsObject();
        var parent = property == "contexts" ? document : document["contexts"]![0]!.AsObject();
        if (raw is null)
        {
            Assert.True(parent.Remove(property));
        }
        else
        {
            parent[property] = JsonNode.Parse(raw);
        }

        fixture.Write(document.ToJsonString());
        var error = await Assert.ThrowsAsync<DataUnavailableException>(fixture.ReadSavedStyles);
        Assert.Contains($"'{property}'", error.Message, StringComparison.Ordinal);
        if (legacyNormalizes)
        {
            var legacy = await fixture.ReadLegacy();
            Assert.Equal(DrawingDocumentReadStatus.Read, legacy.Status);
            Assert.True(legacy.Document.HasValue);
        }
        else
        {
            await Assert.ThrowsAsync<DataUnavailableException>(fixture.ReadLegacy);
        }

        fixture.AssertUnchanged();
        output.WriteLine($"raw {property}={raw ?? "<missing>"}; strict refusal; legacy normalizes={legacyNormalizes}");
    }

    [Fact]
    public async Task SameOpenV2_PreservesExplicitEmptyAndMissingSelectedContext()
    {
        using var fixture = new DrawingReaderFixture();
        fixture.Write(CreateV2Document());
        var read = await fixture.ReadSavedStyles();
        var legacy = await fixture.ReadLegacy();
        Assert.Equal(DrawingDocumentReadStatus.Read, read.Status);
        Assert.Equal(JsonSerializer.Serialize(legacy.Document), JsonSerializer.Serialize(read.Document));
        var classified = ImageSavedDrawings.ClassifySavedStylesRead(read, DrawingReaderFixture.Owner);
        Assert.Equal(ReadState.ReadContextCandidate, classified.State);
        Assert.True(classified.Context.HasValue);
        Assert.Empty(classified.Context.GetValueOrDefault().Layers);
        Assert.Empty(classified.Context.GetValueOrDefault().Objects);
        fixture.AssertUnchanged();

        foreach (string contexts in new[] { "[]", """[{"contextName":"OtherContext","layers":[],"objects":[]}]""" })
        {
            var noStandard = JsonNode.Parse(CreateV2Document())!.AsObject();
            noStandard["contexts"] = JsonNode.Parse(contexts);
            fixture.Write(noStandard.ToJsonString());
            var absent = await fixture.ReadSavedStyles();
            Assert.Equal(DrawingDocumentReadStatus.Read, absent.Status);
            Assert.Equal(ReadState.MissingStandardContext,
                ImageSavedDrawings.ClassifySavedStylesRead(absent, DrawingReaderFixture.Owner).State);
            fixture.AssertUnchanged();
        }

        var core = typeof(FileReadOnlyDrawingDocumentSource).Assembly;
        output.WriteLine($"CoreCLR={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; PID={Environment.ProcessId}; Core MVID={core.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(core.Location)))}");
    }

    [Fact]
    public async Task SameOpenV2_RejectsAmbiguousRequiredArraysAndStandardContext()
    {
        using var fixture = new DrawingReaderFixture();
        var compact = JsonNode.Parse(CreateV2Document())!.ToJsonString();
        foreach (string malformed in new[]
        {
            compact.Replace("\"contexts\":", "\"contexts\":[],\"contexts\":", StringComparison.Ordinal),
            compact.Replace("\"layers\":", "\"layers\":null,\"layers\":", StringComparison.Ordinal),
            compact.Replace("\"objects\":", "\"objects\":[],\"objects\":", StringComparison.Ordinal),
            compact.Replace("\"contextName\":", "\"contextName\":\"OtherContext\",\"contextName\":", StringComparison.Ordinal),
            compact.Replace("\"layers\":", "\"contextName\":\"OtherContext\",\"layers\":", StringComparison.Ordinal),
        })
        {
            Assert.NotEqual(compact, malformed);
            fixture.Write(malformed);
            await Assert.ThrowsAsync<DataUnavailableException>(fixture.ReadSavedStyles);
            fixture.AssertUnchanged();
        }

        var duplicated = JsonNode.Parse(compact)!.AsObject();
        var contexts = duplicated["contexts"]!.AsArray();
        contexts.Add(contexts[0]!.DeepClone());
        fixture.Write(duplicated.ToJsonString());
        await Assert.ThrowsAsync<DataUnavailableException>(fixture.ReadSavedStyles);
        fixture.AssertUnchanged();
    }

    [Fact]
    public async Task SameOpenV2_PreservesOtherReadStatusesLimitsOwnershipAndCancellation()
    {
        using var fixture = new DrawingReaderFixture();
        Assert.Equal(DrawingDocumentReadStatus.NotFound, (await fixture.ReadSavedStyles()).Status);
        Assert.Equal(DrawingDocumentReadStatus.NotFound, (await fixture.ReadLegacy()).Status);
        fixture.Write("""{"objects":[]}""");
        Assert.Equal(DrawingDocumentReadStatus.LegacyFormat, (await fixture.ReadSavedStyles()).Status);
        Assert.Equal(DrawingDocumentReadStatus.LegacyFormat, (await fixture.ReadLegacy()).Status);
        fixture.AssertUnchanged();

        foreach (string invalid in new[]
        {
            """{"version":""",
            """{"version":999,"contexts":[]}""",
            CreateV2Document(new DrawingDocumentKey("MSFT", TimeframeType.Daily)),
            CreateV2Document(new DrawingDocumentKey("AAPL", TimeframeType.Weekly)),
        })
        {
            fixture.Write(invalid);
            await Assert.ThrowsAsync<DataUnavailableException>(fixture.ReadSavedStyles);
            await Assert.ThrowsAsync<DataUnavailableException>(fixture.ReadLegacy);
            fixture.AssertUnchanged();
        }

        fixture.Write(CreateV2Document());
        var smallLimit = new FileReadOnlyDrawingDocumentSource(fixture.Root, maxFileBytes: 16);
        await Assert.ThrowsAsync<DataUnavailableException>(() => smallLimit.ReadSavedStylesV2Async("AAPL", TimeFrame.D1));
        await Assert.ThrowsAsync<DataUnavailableException>(() => smallLimit.ReadAsync("AAPL", TimeFrame.D1));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.Source.ReadSavedStylesV2Async("AAPL", TimeFrame.D1, cts.Token));
        Assert.Equal(cts.Token, cancelled.CancellationToken);
        fixture.AssertUnchanged();
    }

    private static string CreateV2Document(DrawingDocumentKey? owner = null)
    {
        var document = new DrawingDocumentState(DrawingDocumentState.CurrentSchemaVersion, owner ?? DrawingReaderFixture.Owner,
            3, [new DrawingContextState(DrawingContextNames.Standard, [], [])]);
        return JsonSerializer.Serialize(document, DrawingDocumentJsonOptions.Create());
    }

    private sealed class DrawingReaderFixture : IDisposable
    {
        internal static DrawingDocumentKey Owner { get; } = new("AAPL", TimeframeType.Daily);
        private readonly string _path;
        private byte[] _before = [];
        private DateTime _lastWrite;

        internal DrawingReaderFixture()
        {
            Root = Directory.CreateTempSubdirectory("sa-v2-savedstyles-").FullName;
            _path = Path.Combine(Root, "AAPL.Daily.json");
            Source = new FileReadOnlyDrawingDocumentSource(Root);
        }

        internal string Root { get; }
        internal FileReadOnlyDrawingDocumentSource Source { get; }
        internal Task<DrawingDocumentReadResult> ReadLegacy() => Source.ReadAsync("AAPL", TimeFrame.D1);
        internal Task<DrawingDocumentReadResult> ReadSavedStyles() => Source.ReadSavedStylesV2Async("AAPL", TimeFrame.D1);

        internal void Write(string json)
        {
            File.WriteAllText(_path, json);
            _before = File.ReadAllBytes(_path);
            _lastWrite = File.GetLastWriteTimeUtc(_path);
        }

        internal void AssertUnchanged()
        {
            Assert.Equal(_before, File.ReadAllBytes(_path));
            Assert.Equal(_lastWrite, File.GetLastWriteTimeUtc(_path));
            Assert.Equal(_path, Assert.Single(Directory.EnumerateFileSystemEntries(Root)));
        }

        public void Dispose()
        {
            File.Delete(_path);
            Directory.Delete(Root);
        }
    }

    private static void AssertRefused(JsonElement arguments, string expectedParameter)
    {
        var error = Assert.Throws<ToolException>(() => ChartImageToolSupport.ResolveSavedObjectImageSelection(arguments));
        Assert.Equal(ToolErrorCodes.InvalidArgument, error.Code);
        Assert.Equal(expectedParameter, error.Parameter);
    }
}
