#nullable enable
using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using Xunit;

namespace StockAnalyzer.Core.Tests.Common;

/// <summary>The synchronous Save must behave exactly like SaveAsync; SaveAsync itself is untouched.</summary>
public sealed class AtomicJsonFileSaveTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_atomic_json_save_" + Guid.NewGuid().ToString("N"));
    private sealed record Sample(string Name, int Value);
    private string File1 => Path.Combine(_directory, "sample.json");
    public AtomicJsonFileSaveTests() => Directory.CreateDirectory(_directory);
    public void Dispose() { try { Directory.Delete(_directory, recursive: true); } catch (IOException) { } }

    [Fact]
    public void FirstSaveCreatesTheFileWithoutTemporaryOrBackupFiles()
    {
        AtomicJsonFile.Save(File1, new Sample("a", 1));
        Assert.Equal(new Sample("a", 1), JsonSerializer.Deserialize<Sample>(File.ReadAllText(File1)));
        Assert.False(File.Exists(File1 + AtomicJsonFile.TemporarySuffix));
        Assert.False(File.Exists(File1 + AtomicJsonFile.BackupSuffix));
    }

    [Fact]
    public void ReplacementKeepsThePreviousRecordAsBackupUnlessPreserveBackupIsRequested()
    {
        AtomicJsonFile.Save(File1, new Sample("old", 1));
        AtomicJsonFile.Save(File1, new Sample("new", 2));
        Assert.Equal(new Sample("new", 2), JsonSerializer.Deserialize<Sample>(File.ReadAllText(File1)));
        Assert.Equal(new Sample("old", 1), JsonSerializer.Deserialize<Sample>(File.ReadAllText(File1 + AtomicJsonFile.BackupSuffix)));
        File.Delete(File1 + AtomicJsonFile.BackupSuffix);
        AtomicJsonFile.Save(File1, new Sample("newer", 3), preserveBackup: true);
        Assert.False(File.Exists(File1 + AtomicJsonFile.BackupSuffix));
    }

    private sealed class ThrowingSerializationSample
    {
        public string Broken => throw new InvalidOperationException("Serialization failed");
    }

    [Fact]
    public void FailedSaveThrowsAndLeavesThePreviousRecordIntact()
    {
        AtomicJsonFile.Save(File1, new Sample("kept", 7));
        Assert.Throws<InvalidOperationException>(() => AtomicJsonFile.Save(File1, new ThrowingSerializationSample()));
        Assert.Equal(new Sample("kept", 7), JsonSerializer.Deserialize<Sample>(File.ReadAllText(File1)));
        Assert.Empty(Directory.GetFiles(_directory, "*" + AtomicJsonFile.TemporarySuffix));
    }

    [Fact]
    public async Task SaveAsync_UsesUniqueTemporaryFileAndCleansUpAllTemps()
    {
        var tasks = new Task[8];
        for (int i = 0; i < tasks.Length; i++)
        {
            int idx = i;
            tasks[i] = AtomicJsonFile.SaveAsync(Path.Combine(_directory, $"concurrent_{idx}.json"), new Sample($"item_{idx}", idx));
        }
        await Task.WhenAll(tasks);

        Assert.Empty(Directory.GetFiles(_directory, "*" + AtomicJsonFile.TemporarySuffix));
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(PlatformNotSupportedException))]
    public void CommitFallsBackToMoveWhenReplaceFails(Type failure)
    {
        File.WriteAllText(File1, "old");
        string temp = File1 + AtomicJsonFile.TemporarySuffix;
        File.WriteAllText(temp, "new");

        AtomicJsonFile.Commit(temp, File1, File1 + AtomicJsonFile.BackupSuffix, (_, _, _) => throw (Exception)Activator.CreateInstance(failure)!);

        Assert.Equal("new", File.ReadAllText(File1));
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void CommitDoesNotHideAPermissionFailure()
    {
        File.WriteAllText(File1, "old");
        string temp = File1 + AtomicJsonFile.TemporarySuffix;
        File.WriteAllText(temp, "new");

        Assert.Throws<UnauthorizedAccessException>(() =>
            AtomicJsonFile.Commit(temp, File1, null, (_, _, _) => throw new UnauthorizedAccessException()));

        Assert.Equal("old", File.ReadAllText(File1));
    }

    [Fact]
    public async Task SaveProducesTheSameBytesAsSaveAsync()
    {
        var options = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        string sync = Path.Combine(_directory, "sync.json"), async = Path.Combine(_directory, "async.json");
        AtomicJsonFile.Save(sync, new Sample("same", 5), options);
        await AtomicJsonFile.SaveAsync(async, new Sample("same", 5), options);
        Assert.Equal(File.ReadAllBytes(async), File.ReadAllBytes(sync));
    }

    /// <summary>T-AT-06: the shared writer keeps its contract (it overwrites an empty file and keeps the move fallback); only the separate StrictAtomicFile refuses.</summary>
    [Fact]
    public async Task SharedWriterStillOverwritesAnEmptyFile_WhileTheStrictWriterRefusesIt()
    {
        File.WriteAllBytes(File1, Array.Empty<byte>());
        await Assert.ThrowsAsync<StrictWriteException>(() => StrictAtomicFile.WriteAllBytesAsync(File1, new byte[] { (byte)'1' }));
        Assert.Empty(File.ReadAllBytes(File1));

        AtomicJsonFile.Save(File1, new Sample("x", 1), preserveBackup: true);
        Assert.Equal(new Sample("x", 1), JsonSerializer.Deserialize<Sample>(File.ReadAllText(File1)));
        Assert.False(File.Exists(File1 + AtomicJsonFile.BackupSuffix));
    }
}
