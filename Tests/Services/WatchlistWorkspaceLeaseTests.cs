using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Tests.Services;

public sealed class WatchlistWorkspaceLeaseTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("WatchlistLease-").FullName;
    private string Target => Path.Combine(_root, LayoutConstants.DefaultWorkspaceFileName);
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task GuiReadersCoexistAndWriterWaitsForBoth()
    {
        using var first = await WorkspaceWriteLease.StartGuiAsync(Target, true);
        using var second = await WorkspaceWriteLease.StartGuiAsync(Target, true);
        var pending = WorkspaceWriteLease.AcquireAsync(Target, true, TimeProvider.System, default);
        first.Dispose();
        Assert.False(pending.IsCompleted);
        second.Dispose();
        using var writer = await pending;
        var gui = WorkspaceWriteLease.StartGuiAsync(Target, true);
        Assert.False(gui.IsCompleted);
        writer.Dispose();
        using var acquired = await gui;
        acquired.GuardDestination(Target);
    }

    private sealed class JumpClock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Read(ref Milliseconds);
    }

    [Theory]
    [InlineData(4950)]
    [InlineData(5000)]
    public async Task DeadlineWinsAtEquality(long elapsed)
    {
        var clock = new JumpClock();
        using var gui = await WorkspaceWriteLease.StartGuiAsync(Target, true);
        var writer = WorkspaceWriteLease.AcquireAsync(Target, true, clock, default);
        Assert.False(writer.IsCompleted);
        Interlocked.Exchange(ref clock.Milliseconds, elapsed);
        gui.Dispose();
        if (elapsed == 5000)
        {
            var error = await Assert.ThrowsAsync<WatchlistFailureException>(() => writer);
            Assert.Equal(WatchlistFailure.Busy, error.Reason);
        }
        else
        {
            using var lease = await writer;
        }
    }

    [Fact]
    public async Task CrossProcessWriterCrashReleasesLease()
    {
        using (await WorkspaceWriteLease.StartGuiAsync(Target, true)) { }
        var start = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true
        };
        start.Environment["SA_TEST_MARKER"] = Target + WorkspaceWriteLease.Suffix;
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("""
            $ErrorActionPreference = 'Stop'
            $s = [IO.File]::Open($env:SA_TEST_MARKER, 'Open', 'ReadWrite', 'None')
            [Console]::WriteLine('held')
            [Console]::ReadLine()
            $s.Dispose()
            """);
        using var helper = Process.Start(start);
        try
        {
            Assert.Equal("held", await helper.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            using var cancel = new CancellationTokenSource();
            var writer = WorkspaceWriteLease.AcquireAsync(Target, true, TimeProvider.System, cancel.Token);
            Assert.False(writer.IsCompleted);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer);
            var gui = WorkspaceWriteLease.StartGuiAsync(Target, true);
            Assert.False(gui.IsCompleted);
            helper.Kill();
            await helper.WaitForExitAsync();
            using var resumed = await gui;
        }
        finally
        {
            if (!helper.HasExited) helper.Kill();
            await helper.WaitForExitAsync();
        }
    }
}
