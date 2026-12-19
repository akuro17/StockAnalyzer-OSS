using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public sealed class TickerSyncAdmissionTests
{
    private sealed class Recipient { internal int Count; }

    [Theory]
    [InlineData(true, true, true, 2)]
    [InlineData(true, false, true, 2)]
    [InlineData(false, true, true, 2)]
    [InlineData(false, true, false, 1)]
    [InlineData(false, true, false, 0)]
    public async Task ChartSync_StagesDailyTrim_AndReportsOnlyConfirmedSuccess(bool daily, bool succeeds, bool metadata, int deleted)
    {
        var provider = new Mock<IMarketDataProvider>();
        provider.Setup(p => p.DeleteLatestTickerDataAsync("AAA", 2)).ReturnsAsync(deleted);
        var python = new Mock<IPythonService>();
        python.Setup(p => p.CheckUpdatePipelineEnvironmentAsync(It.IsAny<CancellationToken>())).ReturnsAsync(PythonSyncEnvironmentStatus.Ready());
        SyncSessionConfig? received = null;
        python.Setup(p => p.RunUpdatePipelineAsync("AAA", It.IsAny<SyncSessionConfig>(), It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .Callback<string?, SyncSessionConfig, IProgress<int>?, CancellationToken>((_, config, _, _) => received = config)
            .Returns(() => succeeds ? Task.CompletedTask : Task.FromException(new PythonSyncOutcomeException("Synthetic refusal")));
        var dialog = new Mock<IDialogService>();
        var watchlist = new Mock<IWatchlistManager>();
        watchlist.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var dispatcher = new SynchronousDispatcherService();
        using var vm = new TickerListViewModel(provider.Object, python.Object, new WeakReferenceMessenger(), dispatcher,
            watchlist.Object, null!, dialog.Object, null!, new MockChartSettingsManager(), NullLogger<TickerListViewModel>.Instance);
        vm.IsAutoSyncEnabled = false;
        vm.IsTimeSeriesSyncEnabled = daily;
        vm.IsMetadataSyncEnabled = metadata;
        var session = new StubSyncSession(() => new MultiSyncProgressViewModel(vm));
        dialog.Setup(d => d.CreateMultiSyncProgressSession()).Returns(session);
        var messenger = new WeakReferenceMessenger();
        var recipient = new Recipient();
        messenger.Register<Recipient, TickerDataRefreshedMessage>(recipient, (r, _) => r.Count++);
        var frames = new Mock<ITimeFrameManager>();
        var service = new TickerSyncService(python.Object, dialog.Object, dispatcher, provider.Object, frames.Object, messenger);
        int callbacks = 0;
        await service.SyncSingleTickerAsync("AAA", () => { callbacks++; return Task.CompletedTask; });
        session.ViewModel.DeleteLatestBarsCount = 2;
        var item = Assert.Single(session.ViewModel.Items);
        await item.RetryCommand.ExecuteAsync(null);
        if (!succeeds) await item.RetryCommand.ExecuteAsync(null);
        Assert.Equal(daily ? 2 : 0, received!.Value.TrimLatestBarsCount);
        Assert.Equal(!daily && !metadata ? deleted : 0, received.Value.PublishedTrimBarsCount);
        provider.Verify(p => p.DeleteLatestTickerDataAsync(It.IsAny<string>(), It.IsAny<int>()), daily ? Times.Never() : Times.Once());
        Assert.Equal(succeeds ? 1 : 0, recipient.Count);
        Assert.Equal(succeeds ? 1 : 0, callbacks);
        Assert.Equal(succeeds ? SyncStatus.Completed : SyncStatus.Error, item.Status);
        if (!succeeds)
        {
            provider.Verify(p => p.InvalidateMetadataCache(It.IsAny<string>()), Times.Never());
            frames.Verify(p => p.InvalidateCache(It.IsAny<string?>()), Times.Never());
        }
    }
}
