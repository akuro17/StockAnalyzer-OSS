using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.UI;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public sealed class FreshInstallDefaultTabsTests : IDisposable
{
    private readonly string _workspacePath = Path.Combine(
        Path.GetTempPath(),
        "sa_fresh_tabs_" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose()
    {
        try { if (File.Exists(_workspacePath)) File.Delete(_workspacePath); } catch (IOException) { }
    }

    private (WorkspaceCoordinator Coordinator, MainWindowViewModelParts Parts) CreateWiredWorkspace()
    {
        var store = new LayoutStateStore();
        var serialization = new WorkspaceSerializationService();
        var coordinator = new WorkspaceCoordinator(
            store,
            serialization,
            new Mock<IWatchlistManager>().Object,
            Options.Create(new WorkspaceCoordinatorOptions { WorkspacePath = _workspacePath }),
            new SynchronousDispatcherService(),
            NullLogger<WorkspaceCoordinator>.Instance);

        var tabFactory = new MockPanelTabFactory
        {
            CreateTabFunc = id => new WorkspaceViewItem { Id = id, Title = id, ViewModel = new object() }
        };

        var parts = MainWindowViewModelFactory.Create(
            panelTabFactory: tabFactory,
            stateStore: store,
            workspaceCoordinator: coordinator,
            serializationService: serialization);

        return (coordinator, parts);
    }

    [Fact]
    public async Task FreshInstall_MissingWorkspaceFile_PopulatesDefaultLeftRightAndBottomTabs()
    {
        if (File.Exists(_workspacePath)) File.Delete(_workspacePath);
        var (coordinator, parts) = CreateWiredWorkspace();

        await coordinator.InitializeWorkspaceAsync();

        Assert.Equal(new[] { "TickerList" }, parts.Vm.LeftPanelTabs.Select(t => t.Id).ToArray());
        Assert.Equal(new[] { "DataWindow" }, parts.Vm.RightPanelTabs.Select(t => t.Id).ToArray());
        Assert.Equal(new[] { "PortfolioSummary" }, parts.Vm.BottomPanelTabs.Select(t => t.Id).ToArray());
        Assert.Equal(0, parts.Vm.LeftSelectedTabIndex);
        Assert.Equal(0, parts.Vm.RightSelectedTabIndex);
        Assert.Equal(0, parts.Vm.BottomSelectedTabIndex);
        Assert.True(parts.Store.LeftPanel.IsVisible);
        Assert.True(parts.Store.RightPanel.IsVisible);
        Assert.True(parts.Store.BottomPanel.IsVisible);
    }

    [Fact]
    public async Task SavedWorkspaceWithEmptyPanelTabLists_PreservesIntentionallyEmptyPanels()
    {
        var settings = new WorkspaceSettings
        {
            PanelTabIds = new Dictionary<string, List<string>>
            {
                ["Left"] = new(),
                ["Right"] = new(),
                ["Top"] = new(),
                ["Bottom"] = new()
            }
        };
        using (var serializer = new WorkspaceSerializationService())
        {
            await serializer.SaveAsync(settings, _workspacePath);
        }

        var (coordinator, parts) = CreateWiredWorkspace();
        await coordinator.InitializeWorkspaceAsync();

        Assert.Empty(parts.Vm.LeftPanelTabs);
        Assert.Empty(parts.Vm.RightPanelTabs);
        Assert.Empty(parts.Vm.BottomPanelTabs);
    }
}
