using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search.Indexing;
using StockAnalyzer.Core.Services.Search.Knowledge;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

// Swaps the process-wide app base and reads both embedded locales. Run in a nonparallel collection.
[Collection("LocalizationSharedState")]
public sealed class TickerListRelationImportTests : IDisposable
{
    private const string CsvHeader = "from_entity_id,to_entity_id,relation_type,value,value_unit,as_of,source\n";
    private const string CsvRow = "A,B,supplier,25.5,percent,2026-12-01,fixture\n";
    private const string JsonRow = """{"from_entity_id":"A","to_entity_id":"B","relation_type":"supplier","value":25.5,"value_unit":"percent","as_of":"2026-12-01","source":"fixture"}""";
    private readonly ReadOnlyDataRootFixture _fixture = ReadOnlyDataRootFixture.Create(readOnly: false);
    private readonly IDisposable _baseScope;
    private readonly string _oldLocale = LocalizationManager.Instance.CurrentLanguage;
    private readonly Mock<IDialogService> _dialog = new();
    private string? _selected;
    private Func<bool> _confirm = () => true;
    private string? _confirmation, _alert;
    private string Search => SearchStoreWriteLease.GetSearchRoot(_fixture.DataRoot);
    private string Target => Path.Combine(Search, ParquetKnowledgeSnapshotProvider.RelationsFileName);

    public TickerListRelationImportTests()
    {
        _baseScope = _fixture.UseAsBaseDirectory();
        Directory.CreateDirectory(_fixture.DataRoot);
        Assert.Equal(_fixture.DataRoot, PathDiscovery.ResolveDataRootWithoutCreating());
        LocalizationManager.Instance.Initialize("en");
        _dialog.Setup(d => d.ShowOpenFileDialogAsync(It.IsAny<string>(), It.IsAny<string[]>()))
            .Returns((string _, string[] filters) => { Assert.Equal(new[] { "csv", "jsonl" }, filters); return Task.FromResult(_selected); });
        _dialog.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string _, string message) => { _confirmation = message; return Task.FromResult(_confirm()); });
        _dialog.Setup(d => d.ShowAlertAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string _, string message) => { _alert = message; return Task.CompletedTask; });
    }

    private TickerListViewModel CreateVm(IDataStorageState? state = null) => new(
        marketDataProvider:Mock.Of<IMarketDataProvider>(), pythonService:null!, messenger:new WeakReferenceMessenger(),
        dispatcherService:new SynchronousDispatcherService(), watchlistManager:Mock.Of<IWatchlistManager>(w => w.GetAllProfiles() == new System.Collections.Generic.List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>()),
        portfolioManager:null!, dialogService:_dialog.Object, tickerImportService:null!,
        dataStorageState:state, knowledgeImportService:new KnowledgeImportService());

    private async Task Select(string name, string content)
    {
        _selected = Path.Combine(_fixture.Root, name);
        await File.WriteAllTextAsync(_selected, content);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    public async Task CreatesBaseThenReplacesItAndReportsOnlyItsRetainedBackup(string locale)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        loc.Initialize(locale);
        using var vm = CreateVm();
        await Select("old.CsV", CsvHeader + CsvRow);
        await vm.ImportSearchRelationsCommand.ExecuteAsync(null);
        Assert.Contains(Target, _confirmation);
        Assert.Null(_alert);
        Assert.Equal(string.Format(loc["SearchRelationsImport_Success"], 1), vm.StatusMessage);
        byte[] old = await File.ReadAllBytesAsync(Target);
        Assert.Empty(Directory.GetFiles(Search, "*.bak.*"));
        await Select("new.JsOnL", JsonRow + "\n" + JsonRow.Replace("\"B\"", "\"C\""));
        await vm.ImportSearchRelationsCommand.ExecuteAsync(null);
        Assert.Null(_alert);
        string backup = Assert.Single(Directory.GetFiles(Search, "*.bak.*"));
        Assert.Equal(old, await File.ReadAllBytesAsync(backup));
        Assert.Contains(Path.GetFileName(backup), vm.StatusMessage);
        Assert.DoesNotContain(Search, vm.StatusMessage);
        Assert.Contains(string.Format(loc["SearchRelationsImport_Success"], 2), vm.StatusMessage);
        using var provider = new ParquetKnowledgeSnapshotProvider(Search);
        var rows = (await provider.GetSnapshotAsync()).Relations.BaseRows;
        Assert.Equal(new[] { "B", "C" }, rows.Select(r => r.ToEntityId).OrderBy(id => id));
        Assert.All(rows, r => Assert.Equal(0.255m, r.Value));
        Assert.False(File.Exists(Path.Combine(Search, ParquetKnowledgeSnapshotProvider.RelationsOverrideFileName)));
    }

    [Theory]
    [InlineData("x.jsonl", "")]
    [InlineData("x.csv", CsvHeader)]
    [InlineData("x.csv", CsvHeader + CsvRow + CsvRow)]
    [InlineData("x.csv", CsvHeader + "\"broken")]
    [InlineData("x.jsonl", "{")]
    [InlineData("x.jsonl", CsvHeader + CsvRow)]
    [InlineData("x.csv", JsonRow)]
    [InlineData("x.txt", JsonRow)]
    [InlineData("noextension", JsonRow)]
    public async Task InvalidFileNeverReplacesExistingBaseOrCreatesBackup(string name, string contents)
    {
        using var vm = CreateVm();
        await Select("seed.csv", CsvHeader + CsvRow);
        await vm.ImportSearchRelationsCommand.ExecuteAsync(null);
        byte[] old = await File.ReadAllBytesAsync(Target);
        await Select(name, contents);
        await vm.ImportSearchRelationsCommand.ExecuteAsync(null);
        Assert.False(string.IsNullOrWhiteSpace(_alert));
        Assert.Equal(_alert, vm.StatusMessage);
        Assert.Equal(old, await File.ReadAllBytesAsync(Target));
        Assert.Empty(Directory.GetFiles(Search, "*.bak.*"));
    }

    [Theory]
    [InlineData("busy")]
    [InlineData("decline")]
    [InlineData("cancel")]
    [InlineData("dispose")]
    [InlineData("no-selection")]
    [InlineData("read-only")]
    public async Task PrepublicationGuardsPreserveBaseAndDoNotPromiseBackup(string guard)
    {
        using var seed = CreateVm();
        await Select("seed.csv", CsvHeader + CsvRow);
        await seed.ImportSearchRelationsCommand.ExecuteAsync(null);
        byte[] old = await File.ReadAllBytesAsync(Target);
        await Select("new.jsonl", JsonRow.Replace("\"B\"", "\"C\""));
        IDataStorageState? state = guard == "read-only" ? new DataStorageState(
            new DataStorageStatus(false, DataStorageReadOnlyReason.DataRootNotWritable, _fixture.DataRoot, null)) : null;
        using var vm = CreateVm(state);
        using var lease = guard == "busy" ? new FileStream(Path.Combine(Search, SearchStoreWriteLease.LockFileName),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) : null;
        if (guard == "no-selection") _selected = null;
        _confirm = () =>
        {
            if (guard == "cancel") vm.ImportSearchRelationsCommand.Cancel();
            if (guard == "dispose") vm.Dispose();
            return guard != "decline";
        };
        if (guard == "read-only") Assert.False(vm.ImportSearchRelationsCommand.CanExecute(null));
        await vm.ImportSearchRelationsCommand.ExecuteAsync(null);
        if (guard == "busy")
            Assert.Equal(LocalizationManager.Instance["SearchRelationsImport_Busy"], _alert);
        else
            Assert.Null(_alert);
        Assert.Equal(old, await File.ReadAllBytesAsync(Target));
        Assert.Empty(Directory.GetFiles(Search, "*.bak.*"));
    }

    public void Dispose()
    {
        LocalizationManager.Instance.Initialize(_oldLocale);
        _baseScope.Dispose();
        _fixture.Dispose();
    }
}
