using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class ApplicationPythonPathSettingsStoreTests : IDisposable
{
    private readonly string _root;
    private string Config => Path.Combine(_root, "appsettings.json");
    private string Python => Path.Combine(_root, "python interpreter.exe");
    public ApplicationPythonPathSettingsStoreTests()
    {
        _root = Directory.CreateTempSubdirectory("sa_ir02_store_").FullName;
        try { File.WriteAllText(Python, "fixture only"); }
        catch
        {
            try { Dispose(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Preserve the setup error. */ }
            throw;
        }
    }
    public void Dispose() => Directory.Delete(_root, true);
    private ApplicationPythonPathSettingsStore Store => new(Config);

    [Fact]
    public async Task MissingBlankCreatesNeitherFileNorDirectory()
    {
        var dir = Path.Combine(_root, "absent"); var file = Path.Combine(dir, "appsettings.json");
        var store = new ApplicationPythonPathSettingsStore(file);
        var result = await store.SaveAsync("  ", store.Read());
        Assert.False(result.Exists); Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task MissingValidCreatesOnlyMinimalObjectAndResetIsJsonNull()
    {
        var store = Store;
        var saved = await store.SaveAsync(Python, store.Read());
        Assert.Equal("{\"Python\":{\"PythonPath\":" + JsonSerializer.Serialize(Python) + "}}", File.ReadAllText(Config));
        Assert.False(File.ReadAllBytes(Config).AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        await store.SaveAsync(null, saved);
        using var json = JsonDocument.Parse(File.ReadAllText(Config));
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("Python").GetProperty("PythonPath").ValueKind);
    }

    [Theory]
    [InlineData("utf8")][InlineData("utf8bom")][InlineData("utf16le")][InlineData("utf16be")][InlineData("utf32le")][InlineData("utf32be")]
    public async Task ReplacePreservesEveryUnrelatedByteAndEncoding(string encoding)
    {
        Encoding enc = encoding switch { "utf8bom" => new UTF8Encoding(true, true), "utf16le" => new UnicodeEncoding(false, true, true), "utf16be" => new UnicodeEncoding(true, true, true), "utf32le" => new UTF32Encoding(false, true, true), "utf32be" => new UTF32Encoding(true, true, true), _ => new UTF8Encoding(false, true) };
        // Unicode escapes keep this fixture's source text ASCII; the emitted CJK bytes are unchanged.
        string before = "{\r\n/*keep \u65E5\u672C\u8A9E*/\"Keep\":{\"n\":1e2,\"a\":[true,null,]},\r\n\"pYtHon\":{\"Python\\u0050ath\":\"old\", /*tail*/\"Other\":7,},\r\n}";
        byte[] bytes = enc.GetPreamble().Concat(enc.GetBytes(before)).ToArray(); File.WriteAllBytes(Config, bytes);
        var store = Store; await store.SaveAsync(Python, store.Read());
        byte[] expected = enc.GetPreamble().Concat(enc.GetBytes(before.Replace("\"old\"", JsonSerializer.Serialize(Python)))).ToArray();
        Assert.Equal(expected, File.ReadAllBytes(Config));
    }

    [Theory]
    [InlineData("{\"Python:PythonPath\":\"old\",\"z\":1}")]
    [InlineData("{\"Python\":null,\"z\":1}")]
    [InlineData("{\"Python\":{/*keep*/},\"z\":1}")]
    [InlineData("{\"Python\":{\"Other\":3,/*tail*/},\"z\":1}")]
    [InlineData("{\"z\":1,/*tail*/}")]
    [InlineData("{/*empty*/}")]
    public async Task InsertsOrReplacesOnlyLogicalLeaf(string original)
    {
        File.WriteAllText(Config, original); var store = Store;
        var saved = await store.SaveAsync(Python, store.Read());
        Assert.Equal(Python, saved.PythonPath); Assert.Equal(Python, store.Read().PythonPath);
        Assert.Contains(original.Contains("/*tail*/") ? "/*tail*/" : "{", File.ReadAllText(Config));
        if (original.Contains("Python:PythonPath")) Assert.DoesNotContain("\"Python\":", File.ReadAllText(Config));
    }

    [Theory]
    [InlineData("{\"Python\":{\"PythonPath\":null}}")]
    [InlineData("{\"Python:PythonPath\":null}")]
    public async Task UnchangedNullNeverInvokesWriter(string original)
    {
        File.WriteAllText(Config, original);
        var store = new ApplicationPythonPathSettingsStore(Config, (_, _, _) => throw new Exception("must not write"));
        await store.SaveAsync(" ", store.Read()); Assert.Equal(original, File.ReadAllText(Config));
    }

    [Fact]
    public async Task UnchangedStringNeverInvokesWriter()
    {
        File.WriteAllText(Config, "{\"Python\":{\"PythonPath\":" + JsonSerializer.Serialize(Python) + "}}");
        var store = new ApplicationPythonPathSettingsStore(Config, (_, _, _) => throw new Exception("must not write"));
        await store.SaveAsync(Python, store.Read());
    }

    [Theory]
    [InlineData("not json")][InlineData("[]")]
    [InlineData("{\"Python\":\"scalar\"}")][InlineData("{\"Python\":[]}")]
    [InlineData("{\"Python\":{\"PythonPath\":{} }}")]
    [InlineData("{\"Python\":{\"PythonPath\":null},\"python:pythonpath\":\"x\"}")]
    [InlineData("{\"Python\":{\"PythonPath\":null,\"PYTHONPATH\":null}}")]
    [InlineData("{\"x\":1,\"X\":2}")]
    [InlineData("""{"Python":{"PythonPath":"first"},"python":{"PYTHONPATH":"other"}}""")]
    [InlineData("""{"Python":{"First":1},"python":{"FIRST":2}}""")]
    [InlineData("""{"Python":{"First":1},"python":"incompatible"}""")]
    public void InvalidDocumentsNeverOverwrite(string original)
    {
        File.WriteAllText(Config, original); Assert.Throws<PythonPathSettingsException>(() => Store.Read());
        Assert.Equal(original, File.ReadAllText(Config));
    }

    [Theory]
    [InlineData("relative.exe")][InlineData("~/python")][InlineData("missing")]
    public async Task InvalidPathPreservesOriginal(string invalid)
    {
        File.WriteAllText(Config, "{\"Keep\":42}"); var store = Store;
        Assert.Equal(PythonPathSettingsFailure.InvalidPath, (await Assert.ThrowsAsync<PythonPathSettingsException>(() => store.SaveAsync(invalid, store.Read()))).Failure);
        Assert.Equal("{\"Keep\":42}", File.ReadAllText(Config));
    }

    [Fact]
    public async Task ObservedExternalEditAndNewFileRejectStaleReceipt()
    {
        var store = Store; var receipt = store.Read(); File.WriteAllText(Config, "{\"other\":1}");
        var ex = await Assert.ThrowsAsync<PythonPathSettingsException>(() => store.SaveAsync(Python, receipt));
        Assert.Equal(PythonPathSettingsFailure.Conflict, ex.Failure); Assert.Equal("{\"other\":1}", File.ReadAllText(Config));
        receipt = store.Read(); File.WriteAllText(Config, "{\"other\":2}");
        await Assert.ThrowsAsync<PythonPathSettingsException>(() => store.SaveAsync(Python, receipt));
        Assert.Equal("{\"other\":2}", File.ReadAllText(Config));
    }

    [Fact]
    public async Task ConflictDuringStagingLeavesExternalEditAndCleansTemporaryFile()
    {
        File.WriteAllText(Config, "{}");
        var store = new ApplicationPythonPathSettingsStore(Config, (path, writer, ct) => AtomicFileWriter.WriteStreamAsync(path, async (stream, token) =>
        { File.WriteAllText(Config, "{\"external\":true}"); await writer(stream, token); }, ct));
        await Assert.ThrowsAsync<PythonPathSettingsException>(() => store.SaveAsync(Python, store.Read()));
        Assert.Equal("{\"external\":true}", File.ReadAllText(Config)); Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task InjectedDiskOrReplaceFailureLeavesOriginal(bool denied)
    {
        File.WriteAllText(Config, "{}");
        var store = new ApplicationPythonPathSettingsStore(Config, (_, _, _) => denied ? throw new UnauthorizedAccessException("replace denied") : throw new IOException("disk full"));
        await Assert.ThrowsAnyAsync<Exception>(() => store.SaveAsync(Python, store.Read()));
        Assert.Equal("{}", File.ReadAllText(Config));
    }

    [Fact]
    public async Task CancellationBeforeCommitAndWhileWaitingLeavesOriginal()
    {
        File.WriteAllText(Config, "{}"); var store = Store; var receipt = store.Read();
        using var held = await SerializedPathGate.AcquireAsync(Config);
        using var cts = new CancellationTokenSource(); var save = store.SaveAsync(Python, receipt, cts.Token); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save); Assert.Equal("{}", File.ReadAllText(Config));
    }

    [UnixFact]
    public async Task ExistingRestrictiveModeIsPresentOnStageAndPublishedConfiguration()
    {
        if (OperatingSystem.IsWindows()) throw new InvalidOperationException("Unix fixture selected on Windows.");
        File.WriteAllText(Config, "{}");
        const UnixFileMode expected = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(Config, expected);
        var writer = new ApplicationPythonPathSettingsStore(Config, (path, write, ct) => AtomicFileWriter.WriteStreamAsync(path, async (stream, token) =>
        {
            await write(stream, token);
            Assert.Equal(expected, File.GetUnixFileMode(Assert.IsType<FileStream>(stream).SafeFileHandle));
        }, ct));
        var saved = await writer.SaveAsync(Python, writer.Read());
        Assert.Equal(expected, saved.UnixMode); Assert.Equal(expected, File.GetUnixFileMode(Config));
    }

    [UnixFact]
    public async Task ChangedOriginalModeRejectsStaleReceiptBeforePublishing()
    {
        if (OperatingSystem.IsWindows()) throw new InvalidOperationException("Unix fixture selected on Windows.");
        File.WriteAllText(Config, "{}");
        File.SetUnixFileMode(Config, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var store = Store; var original = store.Read();
        File.SetUnixFileMode(Config, UnixFileMode.UserRead);
        Assert.Equal(PythonPathSettingsFailure.Conflict,
            (await Assert.ThrowsAsync<PythonPathSettingsException>(() => store.SaveAsync(Python, original))).Failure);
        Assert.Equal("{}", File.ReadAllText(Config)); Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(Config));
    }

    public sealed class UnixFactAttribute : FactAttribute
    {
        public UnixFactAttribute()
        {
            if (OperatingSystem.IsWindows()) Skip = "Actual POSIX mode behavior requires a Unix host.";
        }
    }

    [Fact]
    public void DirectoryAndReadDenialAreNotMissingConfiguration()
    {
        Assert.ThrowsAny<Exception>(() => new ApplicationPythonPathSettingsStore(_root).Read());
        File.WriteAllText(Config, "{}");
        using var locked = new FileStream(Config, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.ThrowsAny<IOException>(() => Store.Read());
    }
}
