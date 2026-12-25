using System;
using System.IO;
using System.Threading;
using StockAnalyzer.Core.Interfaces;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class WatchlistExternalWriteServiceTests
{
    [Fact]
    public void AbandonedPreparationReleasesLeaseEvenWithoutCompletion()
    {
        using var source = new CancellationTokenSource();
        using var lease = new MemoryStream();
        using var pending = new PreparedWatchlistWrite(null, lease, _ => Assert.Fail("Unexpected commit"), source.Token);
        source.Cancel();
        Assert.False(lease.CanRead);
        Assert.Throws<OperationCanceledException>(() => pending.Complete(() => ("ignored", true), source.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyWinningAdmissionPublishesOnceAndKeepsLeaseThroughCommit(bool accepted)
    {
        using var source = new CancellationTokenSource();
        using var lease = new MemoryStream();
        int calls = 0;
        using var pending = new PreparedWatchlistWrite(null, lease, _ =>
        {
            calls++;
            source.Cancel();
            Assert.True(lease.CanRead);
        }, source.Token);
        Assert.Equal("envelope", pending.Complete(() => ("envelope", accepted), source.Token));
        Assert.False(lease.CanRead);
        Assert.Equal(accepted ? 1 : 0, calls);
        Assert.Throws<InvalidOperationException>(() => pending.Complete(() => ("retry", true), default));
    }
}
