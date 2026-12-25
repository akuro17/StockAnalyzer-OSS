using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class WatchlistWorkspaceStoreTests : IDisposable
{
    private const string Original = """{"WatchlistProfiles":[],"v":1}""";
    private readonly string _root = Directory.CreateTempSubdirectory("WatchlistStore-").FullName;
    private readonly string _path;
    private readonly WatchlistWorkspaceStore _store;

    public WatchlistWorkspaceStoreTests()
    {
        _path = Path.Combine(_root, LayoutConstants.DefaultWorkspaceFileName);
        _store = new(_path, NullLogger<WatchlistWorkspaceStore>.Instance);
        File.WriteAllText(_path, Original);
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"WatchlistProfiles":null}""")]
    [InlineData("""{"WatchlistProfiles":[null]}""")]
    [InlineData("""{"WatchlistProfiles":[],"watchlistProfiles":[]}""")]
    [InlineData("""{"WatchlistProfiles":[],"SchemaVersion":999}""")]
    [InlineData("""{"WatchlistProfiles":[],"Unknown":{"a":1,"A":2}}""")]
    [InlineData("""{"WatchlistProfiles":[{"Name":"A","Items":[]}]}""")]
    [InlineData("""{"WatchlistProfiles":[{"Id":"00000000-0000-0000-0000-000000000001","Name":"X","Color":"#808080","Items":[]}]}""")]
    public async Task RejectsUnsafeSnapshotsWithoutRepair(string json)
    {
        File.WriteAllText(_path, json);
        var ex = await Record.ExceptionAsync(() => _store.LoadAsync(default));
        Assert.True(ex is InvalidDataException or InvalidOperationException or System.Text.Json.JsonException, ex?.ToString());
        Assert.Equal(json, File.ReadAllText(_path));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void EqualLengthAndTimestampCannotHideExternalChange()
    {
        var stamp = File.GetLastWriteTimeUtc(_path);
        string external = Original.Replace(":1", ":2");
        File.WriteAllText(_path, external);
        File.SetLastWriteTimeUtc(_path, stamp);
        var error = Assert.Throws<WatchlistFailureException>(() => _store.Publish(Encoding.UTF8.GetBytes(Original), "{}"u8.ToArray(), default));
        Assert.Equal(WatchlistFailure.Busy, error.Reason);
        Assert.Equal(external, File.ReadAllText(_path));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void PrecommitCancellationCannotCreateTempOrBackup()
    {
        Assert.Throws<OperationCanceledException>(() =>
            _store.Publish(Encoding.UTF8.GetBytes(Original), "{}"u8.ToArray(), new CancellationToken(true)));
        Assert.Equal(Original, File.ReadAllText(_path));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void BackupFailureNeverFallsBackToOverwrite()
    {
        Directory.CreateDirectory(_path + LayoutConstants.BackupWorkspaceExtension);
        Assert.Throws<WatchlistFailureException>(() => _store.Publish(Encoding.UTF8.GetBytes(Original), "{}"u8.ToArray(), default));
        Assert.Equal(Original, File.ReadAllText(_path));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public async Task ReadOnlyGuiCannotUseManualDefaultOrReservedPaths()
    {
        using var gui = await WorkspaceWriteLease.StartGuiAsync(_path, false);
        Assert.Throws<UnauthorizedAccessException>(() => gui.GuardDestination(Path.Combine(_root, ".", Path.GetFileName(_path))));
        Assert.Throws<UnauthorizedAccessException>(() => gui.GuardDestination(_path + WorkspaceWriteLease.Suffix));
        Assert.Throws<UnauthorizedAccessException>(() => gui.GuardDestination(_path + LayoutConstants.BackupWorkspaceExtension));
        gui.GuardDestination(Path.Combine(_root, "other.json"));
        Assert.Single(Directory.GetFiles(_root));
    }
}
