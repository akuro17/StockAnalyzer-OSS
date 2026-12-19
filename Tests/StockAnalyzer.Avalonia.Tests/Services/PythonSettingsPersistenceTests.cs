using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Avalonia.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public sealed class PythonSettingsPersistenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_ir02_prefs_" + Guid.NewGuid().ToString("N"));
    public PythonSettingsPersistenceTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);
    [Fact]
    public async Task CheckedAndLegacyShareWriterAndRoundTrip()
    {
        string file = Path.Combine(_root, "prefs.json"); var manager = new PythonSettingsManager(file);
        manager.SetShowUpdateConfirmationDialog(false); await manager.SaveCheckedAsync();
        var read = new PythonSettingsManager(file); await read.LoadAsync(); Assert.False(read.ShowUpdateConfirmationDialog);
        manager.SetShowUpdateConfirmationDialog(true); await manager.SaveAsync(); await read.LoadAsync(); Assert.True(read.ShowUpdateConfirmationDialog);
    }
    [Fact]
    public async Task CheckedPropagatesFailureWhileLegacyStillSwallows()
    {
        var manager = new PythonSettingsManager(_root);
        await Assert.ThrowsAnyAsync<Exception>(() => manager.SaveCheckedAsync());
        await manager.SaveAsync(); Assert.True(Directory.Exists(_root));
    }
    [Fact]
    public async Task CancellationDoesNotCreateFile()
    {
        string path = Path.Combine(_root, "prefs.json"); var manager = new PythonSettingsManager(path);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.SaveCheckedAsync(new CancellationToken(true)));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task CancellationAwareWriterRejectsBeforeCreatingMissingDirectory()
    {
        string directory = Path.Combine(_root, "must-not-create");
        string path = Path.Combine(directory, "prefs.json");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AtomicJsonFile.SaveAsync(path, new Sample("unused", 1), options: null,
                preserveBackup: false, cancellationToken: new CancellationToken(true)));
        Assert.False(Directory.Exists(directory));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringSerializationPreservesTargetBackupAndCleansStaging(bool targetExists)
    {
        string path = Path.Combine(_root, "prefs.json");
        var original = SeedFiles(path, targetExists);
        using var cancellation = new CancellationTokenSource();
        var payload = new CancellingSequence(cancellation, _root);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AtomicJsonFile.SaveAsync(path, payload, options: null,
                preserveBackup: false, cancellationToken: cancellation.Token));

        Assert.True(payload.StagingObserved);
        Assert.Equal(cancellation.Token, payload.ObservedToken);
        Assert.True(payload.Disposed);
        AssertOriginalFiles(original);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedSerializationCancellationIsObservedImmediatelyBeforeCommit(bool targetExists)
    {
        string path = Path.Combine(_root, "prefs.json");
        var original = SeedFiles(path, targetExists);
        using var cancellation = new CancellationTokenSource();
        FileStream? staging = null;
        bool serializationCompleted = false;
        Func<FileStream, Task> serialize = async stream =>
        {
            staging = stream;
            await stream.WriteAsync("{\"complete\":true}"u8.ToArray());
            serializationCompleted = true;
            cancellation.Cancel();
        };

        // Isolate the final gate without adding a test-only publication hook to production.
        // This serializer succeeds even after requesting cancellation, unlike most cancellable I/O.
        var core = typeof(AtomicJsonFile).GetMethod("SaveAsyncCore", BindingFlags.NonPublic | BindingFlags.Static,
            binder: null, types: [typeof(string), typeof(Func<FileStream, Task>), typeof(bool), typeof(CancellationToken)], modifiers: null);
        Assert.NotNull(core);
        var save = Assert.IsAssignableFrom<Task>(core.Invoke(null, [path, serialize, false, cancellation.Token]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save);

        Assert.True(serializationCompleted);
        Assert.NotNull(staging);
        Assert.False(staging.CanWrite);
        AssertOriginalFiles(original);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptInSaveKeepsLegacySyncAndTypeInfoBytesAndBackupSemantics(bool preserveBackup)
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };
        var payload = new Sample("same", 5);
        string[] paths = ["sync.json", "legacy.json", "type-info.json", "cancellable.json"];
        byte[] previous = "{\"previous\":1}"u8.ToArray();
        byte[] existingBackup = "{\"backup\":2}"u8.ToArray();
        foreach (string name in paths)
        {
            File.WriteAllBytes(Path.Combine(_root, name), previous);
            File.WriteAllBytes(Path.Combine(_root, name) + ".bak", existingBackup);
        }

        AtomicJsonFile.Save(Path.Combine(_root, paths[0]), payload, options, preserveBackup);
        await AtomicJsonFile.SaveAsync(Path.Combine(_root, paths[1]), payload, options, preserveBackup);
        await AtomicJsonFile.SaveAsync(Path.Combine(_root, paths[2]), payload,
            (JsonTypeInfo<Sample>)options.GetTypeInfo(typeof(Sample)), preserveBackup);
        using var cancellation = new CancellationTokenSource();
        Task save = AtomicJsonFile.SaveAsync(Path.Combine(_root, paths[3]), payload, options, preserveBackup, cancellation.Token);
        await save;
        cancellation.Cancel(); // The completed operation must not be retroactively reported as unsaved.
        Assert.True(save.IsCompletedSuccessfully);

        byte[] expected = JsonSerializer.SerializeToUtf8Bytes(payload, options);
        foreach (string name in paths)
        {
            Assert.Equal(expected, File.ReadAllBytes(Path.Combine(_root, name)));
            Assert.Equal(preserveBackup ? existingBackup : previous, File.ReadAllBytes(Path.Combine(_root, name) + ".bak"));
        }
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task CancelledCheckedSaveWhileWaitingReleasesGateAndCanRetry()
    {
        string path = Path.Combine(_root, "prefs.json");
        var manager = new PythonSettingsManager(path);
        await manager.SaveCheckedAsync();
        manager.SetShowUpdateConfirmationDialog(false);
        var original = SnapshotFiles();
        using var cancellation = new CancellationTokenSource();
        using (await SerializedPathGate.AcquireAsync(path))
        {
            var save = manager.SaveCheckedAsync(cancellation.Token);
            Assert.False(save.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save);
            AssertOriginalFiles(original);
        }

        await manager.SaveCheckedAsync();
        var read = new PythonSettingsManager(path);
        await read.LoadAsync();
        Assert.False(read.ShowUpdateConfirmationDialog);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task CheckedSaveSuccessRemainsCommittedAfterCallerCancellation()
    {
        string path = Path.Combine(_root, "prefs.json");
        var manager = new PythonSettingsManager(path);
        await manager.SaveAsync();
        byte[] previous = File.ReadAllBytes(path);
        manager.SetShowUpdateConfirmationDialog(false);
        using var cancellation = new CancellationTokenSource();
        Task save = manager.SaveCheckedAsync(cancellation.Token);
        await save;
        cancellation.Cancel();
        Assert.True(save.IsCompletedSuccessfully);
        var read = new PythonSettingsManager(path);
        await read.LoadAsync();
        Assert.False(read.ShowUpdateConfirmationDialog);
        Assert.Equal(previous, File.ReadAllBytes(path + ".bak"));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task CancellationAwareSerializationFailurePreservesTargetBackupAndCleansStaging()
    {
        string path = Path.Combine(_root, "prefs.json");
        var original = SeedFiles(path, targetExists: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AtomicJsonFile.SaveAsync(path, new ThrowingSample(), options: null,
                preserveBackup: false, cancellationToken: CancellationToken.None));
        AssertOriginalFiles(original);
    }

    private Dictionary<string, byte[]> SeedFiles(string path, bool targetExists)
    {
        if (targetExists) File.WriteAllText(path, "{\"keptTarget\":true}");
        File.WriteAllText(path + ".bak", "{\"keptBackup\":true}");
        return SnapshotFiles();
    }

    private Dictionary<string, byte[]> SnapshotFiles()
        => Directory.GetFiles(_root).ToDictionary(path => Path.GetFileName(path)!, File.ReadAllBytes);

    private void AssertOriginalFiles(Dictionary<string, byte[]> original)
    {
        Assert.Equal(original.Keys.OrderBy(name => name, StringComparer.Ordinal),
            Directory.GetFiles(_root).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));
        foreach (var entry in original)
            Assert.Equal(entry.Value, File.ReadAllBytes(Path.Combine(_root, entry.Key)));
    }

    private sealed record Sample(string Name, int Value);
    private sealed class ThrowingSample
    {
        public string Value => throw new InvalidOperationException("fixture serialization failure");
    }

    private sealed class CancellingSequence(CancellationTokenSource cancellation, string root) : IAsyncEnumerable<int>, IAsyncEnumerator<int>
    {
        private int _moves;
        public CancellationToken ObservedToken { get; private set; }
        public bool StagingObserved { get; private set; }
        public bool Disposed { get; private set; }
        public int Current => 1;
        public IAsyncEnumerator<int> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            ObservedToken = cancellationToken;
            return this;
        }
        public ValueTask<bool> MoveNextAsync()
        {
            if (_moves++ == 0)
            {
                StagingObserved = Directory.GetFiles(root, "*.tmp").Length == 1;
                return ValueTask.FromResult(true);
            }
            cancellation.Cancel();
            ObservedToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(false);
        }
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
