using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;
using static StockAnalyzer.TestSupport.TestDataStorageState;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// The Import Time Series dialog: every transition of its state table (Idle, Loaded, Checking, Checked, Saving, Saved), what enables each command, the headings that choose
/// the columns, the start date and its warnings, the one-line footer, and the request that Save sends. The file is read by the real parser; the storage service is a double
/// that records what it was asked.
/// </summary>
[Collection("LocalizationSharedState")]
public sealed class UserTimeSeriesImportViewModelTests : IDisposable
{
    private const string GoodCsv = "Date,Open,High,Low,Close,Volume\n2024-01-02,10,11,9,10.5,1000\n2024-01-03,10.5,12,10,11,1200\n";
    private const string OddCsv = "Day,A,B,C,D,E\n2024-01-02,10,11,9,10.5,1000\n2024-01-03,10.5,12,10,11,1200\n";
    private const string NoDateCsv = "Open,High,Low,Close,Volume\n10,11,9,10.5,1000\n10.5,12,10,11,1200\n11,12,10,11.5,900\n";
    private const string IntradayCsv =
        "Date,Open,High,Low,Close\n2024-03-04T09:00:00,10,11,9,10.5\n2024-03-04T10:00:00,10.5,12,10,11\n2024-03-04T11:00:00,11,12,10,11.5\n";
    private const string TimedDailyCsv = "Date,Open,High,Low,Close\n2024-03-04 15:00,10,11,9,10.5\n2024-03-05 15:00,10.5,12,10,11\n";
    private const string BadRowCsv = "Date,Open,High,Low,Close,Volume\n2024-01-02,10,11,9,10.5,1000\n2024-01-03,oops,12,10,11,1200\n2024-01-04,10,11,9,10.5,1000\n";
    private static readonly DateTime Today = new(2026, 12, 10);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Today.AddHours(12), TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeService : IUserSeriesImportService
    {
        public List<UserSeriesImportRequest> Previews { get; } = new();
        public List<UserSeriesImportRequest> Imports { get; } = new();
        public ExistingSeriesFingerprint Fingerprint { get; set; } = new(true, 1234, 5678, 3, new DateTime(2024, 1, 1), new DateTime(2024, 1, 3));
        public Func<UserSeriesImportRequest, UserSeriesImportPlan>? PlanOverride { get; set; }
        public Func<UserSeriesImportRequest, CancellationToken, Task<UserSeriesImportResult>>? ImportOverride { get; set; }

        public Task<UserSeriesImportPlan> PreviewAsync(UserSeriesImportRequest request, CancellationToken cancellationToken = default)
        {
            Previews.Add(request);
            if (PlanOverride is not null) return Task.FromResult(PlanOverride(request));
            UserSeriesSymbolPolicy.TryNormalize(request.SymbolInput, out string symbol);
            return Task.FromResult(new UserSeriesImportPlan
            {
                CanApply = true,
                Symbol = symbol,
                Fingerprint = Fingerprint,
                Merge = new UserSeriesMergePreview { CanApply = true, IncomingCount = request.Bars.Count, ResultCount = request.Bars.Count },
            });
        }

        public Task<UserSeriesImportResult> ImportAsync(UserSeriesImportRequest request, CancellationToken cancellationToken = default)
        {
            Imports.Add(request);
            if (ImportOverride is not null) return ImportOverride(request, cancellationToken);
            UserSeriesSymbolPolicy.TryNormalize(request.SymbolInput, out string symbol);
            return Task.FromResult(new UserSeriesImportResult { Status = UserSeriesImportStatus.Succeeded, Symbol = symbol, Merge = new UserSeriesMergePreview { CanApply = true, ResultCount = 5 } });
        }

        public Task<UserSeriesMetadataSaveResult> SaveMetadataAsync(string symbolInput, UserSeriesMetadataInput metadata, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The import dialog never writes metadata.");

        public Task<UserSeriesDeleteResult> DeleteSeriesAsync(string symbolInput, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The import dialog never deletes a series.");
    }

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sa_us_dialog_" + Guid.NewGuid().ToString("N"));
    private readonly FakeService _service = new();
    private readonly Mock<IDialogService> _dialog = new();
    private readonly List<UserTimeSeriesImportViewModel> _created = new();

    public UserTimeSeriesImportViewModelTests()
    {
        LocalizationManager.Instance.Initialize("en");
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        foreach (var vm in _created) vm.Dispose();
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private string WriteFile(string name, string content)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private UserTimeSeriesImportViewModel Open(IDataStorageState? storage = null)
    {
        var vm = new UserTimeSeriesImportViewModel(_service, new UserSeriesImportParser(), _dialog.Object, NullLogger<UserTimeSeriesImportViewModel>.Instance, storage, new FixedTime());
        _created.Add(vm);
        return vm;
    }

    private async Task ChooseAsync(UserTimeSeriesImportViewModel vm, string? path)
    {
        _dialog.Setup(d => d.ShowOpenFileDialogAsync(It.IsAny<string>(), It.IsAny<string[]?>())).ReturnsAsync(path);
        await vm.ChooseFileCommand.ExecuteAsync(null);
    }

    /// <summary>A dialog in Loaded with a valid name and the given file.</summary>
    private async Task<UserTimeSeriesImportViewModel> LoadedAsync(string content = GoodCsv, string fileName = "good.csv", string name = "MYIDX")
    {
        var vm = Open();
        vm.SymbolInput = name;
        await ChooseAsync(vm, WriteFile(fileName, content));
        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        return vm;
    }

    private async Task<UserTimeSeriesImportViewModel> CheckedAsync(string content = GoodCsv, string fileName = "good.csv")
    {
        var vm = await LoadedAsync(content, fileName);
        await vm.CheckFileCommand.ExecuteAsync(null);
        Assert.Equal(UserTimeSeriesImportState.Checked, vm.State);
        return vm;
    }

    private static string Label(UserSeriesColumnChoice? choice) => choice?.Label ?? string.Empty;

    private static UserSeriesColumnChoice Column(UserTimeSeriesImportViewModel vm, string label) => vm.ColumnChoices.Single(c => c.Label == label);

    private sealed record ShownRow(
        UserSeriesPreviewCell Date, UserSeriesPreviewCell Open, UserSeriesPreviewCell High, UserSeriesPreviewCell Low, UserSeriesPreviewCell Close, UserSeriesPreviewCell Volume, bool IsValid);

    /// <summary>The data rows of the table, each value taken from the column its heading names.</summary>
    private static IReadOnlyList<ShownRow> Rows(UserTimeSeriesImportViewModel vm)
    {
        int?[] columns = vm.IsJson
            ? new int?[] { 0, 1, 2, 3, 4, 5 }
            : new[]
            {
                vm.IsStartDateSelected ? UserSeriesFileColumn.GeneratedDateIndex : vm.DateColumn?.Index,
                vm.OpenColumn?.Index, vm.HighColumn?.Index, vm.LowColumn?.Index, vm.CloseColumn?.Index, vm.VolumeColumn?.Index,
            };
        List<int> shown = vm.FileColumns.Select(column => column.Index).ToList();
        return vm.TableRows.Where(row => !row.IsNameRow).Select(row =>
        {
            UserSeriesPreviewCell[] values = columns.Select(index => index is int i ? row.Cells[shown.IndexOf(i)] : new UserSeriesPreviewCell(string.Empty, true)).ToArray();
            return new ShownRow(values[0], values[1], values[2], values[3], values[4], values[5], row.IsValid);
        }).ToList();
    }

    // ---- Idle -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void OpensIdle_WithNothingShown_AndOnlyChooseFileAndCancelAvailable()
    {
        var vm = Open();

        Assert.Equal(UserTimeSeriesImportState.Idle, vm.State);
        Assert.False(vm.HasFile);
        Assert.Empty(Rows(vm));
        Assert.Empty(vm.WarningLines);
        Assert.Equal(string.Empty, vm.FooterMessage);
        Assert.Equal(string.Empty, vm.ResolvedSymbolText);
        Assert.Equal(Today, vm.StartDate);
        Assert.True(vm.ChooseFileCommand.CanExecute(null));
        Assert.False(vm.CheckFileCommand.CanExecute(null));
        Assert.False(vm.ExecuteCommand.CanExecute(null));
        Assert.True(vm.CancelCommand.CanExecute(null));
    }

    [Fact]
    public async Task CancellingTheFileChooser_StaysIdle()
    {
        var vm = Open();

        await ChooseAsync(vm, null);

        Assert.Equal(UserTimeSeriesImportState.Idle, vm.State);
        _dialog.Verify(d => d.ShowOpenFileDialogAsync(It.IsAny<string>(), It.Is<string[]?>(e => e!.SequenceEqual(new[] { "csv", "tsv", "txt", "json" }))), Times.Once);
    }

    [Fact]
    public void TheNameShowsTheSymbolItBecomes_AndNamesTheFirstProblemWhenItIsInvalid()
    {
        var vm = Open();

        vm.SymbolInput = "nikkei";
        Assert.Equal("USR-NIKKEI", vm.ResolvedSymbolText);
        Assert.True(vm.IsSymbolValid);
        Assert.Equal(string.Empty, vm.FooterMessage);

        vm.SymbolInput = "bad name!";
        Assert.Equal(string.Empty, vm.ResolvedSymbolText);
        Assert.False(vm.IsSymbolValid);
        Assert.Contains("USR-", vm.FooterMessage);

        vm.SymbolInput = "ok";
        Assert.Equal(string.Empty, vm.FooterMessage);
    }

    [Theory]
    [InlineData("missing.csv")]
    public async Task AFileThatCannotBeRead_StaysIdle_WithTheReasonInTheFooter(string name)
    {
        var vm = Open();

        await ChooseAsync(vm, Path.Combine(_folder, name));

        Assert.Equal(UserTimeSeriesImportState.Idle, vm.State);
        Assert.Equal(string.Empty, vm.FilePath);
        Assert.StartsWith("The file could not be read:", vm.FooterMessage);
    }

    [Theory]
    [InlineData("notes.xyz", "x")]
    [InlineData("empty.csv", "")]
    [InlineData("quote.csv", "a,\"b")]
    [InlineData("broken.json", "{")]
    public async Task AFileThatCannotBeShownAtAll_StaysIdle_WithTheReasonInTheFooter(string name, string content)
    {
        var vm = Open();

        await ChooseAsync(vm, WriteFile(name, content));

        Assert.Equal(UserTimeSeriesImportState.Idle, vm.State);
        Assert.Equal(string.Empty, vm.FilePath);
        Assert.NotEqual(string.Empty, vm.FooterMessage);
        Assert.Empty(Rows(vm));
        Assert.False(vm.CheckFileCommand.CanExecute(null));
    }

    // ---- Loaded: the table -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AGoodFile_IsLoaded_WithTheColumnsRecognized_AndTheTableFilled()
    {
        var vm = await LoadedAsync();

        Assert.True(vm.HasFile);
        Assert.Equal(new[] { "Date", "Open", "High", "Low", "Close", "Volume" }, new[] { vm.DateColumn, vm.OpenColumn, vm.HighColumn, vm.LowColumn, vm.CloseColumn, vm.VolumeColumn }.Select(Label));
        Assert.False(vm.IsStartDateSelected);
        Assert.Equal(2, Rows(vm).Count);
        Assert.Equal("2024-01-02", Rows(vm)[0].Date.Text);
        Assert.Equal("10.5", Rows(vm)[0].Close.Text);
        Assert.Equal("1200", Rows(vm)[1].Volume.Text);
        Assert.Empty(vm.WarningLines);
        Assert.Equal(string.Empty, vm.FooterMessage);
        Assert.True(vm.CheckFileCommand.CanExecute(null));
        Assert.True(vm.ExecuteCommand.CanExecute(null)); // Save does not wait for Check File
    }

    [Fact]
    public async Task SaveWithoutACheck_ChecksFirst_ThenStores()
    {
        var vm = await LoadedAsync();

        await vm.ExecuteCommand.ExecuteAsync(null);

        Assert.Single(_service.Previews);
        Assert.Equal(_service.Fingerprint, Assert.Single(_service.Imports).ExpectedFingerprint);
        Assert.Equal(UserTimeSeriesImportState.Saved, vm.State);
    }

    [Fact]
    public async Task SaveWithoutACheck_StoresNothing_WhenTheCheckRefuses()
    {
        _service.PlanOverride = _ => new UserSeriesImportPlan
        {
            CanApply = false,
            Errors = new[] { new UserSeriesRowError(0, UserSeriesErrorCode.SymbolExists, "USR-MYIDX is already registered.") },
        };
        var vm = await LoadedAsync();

        await vm.ExecuteCommand.ExecuteAsync(null);

        Assert.Empty(_service.Imports);
        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Equal("USR-MYIDX is already registered.", vm.FooterMessage);
    }

    [Fact]
    public async Task CheckFile_SaysThatItPassed_AndTheResultGoesAwayWhenAnInputChanges()
    {
        var vm = await LoadedAsync();
        Assert.False(vm.HasCheckMessage);

        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.Equal("Check passed: 2 rows can be saved (2024-01-02 to 2024-01-03).", vm.CheckMessage);
        Assert.False(vm.IsCheckFailed);
        Assert.False(vm.IsCheckPartial);

        vm.SymbolInput = "other";
        Assert.False(vm.HasCheckMessage);
    }

    [Fact]
    public async Task CheckFile_WithLowAndCloseSwapped_SaysHowManyRowsCannotBeRead_EveryTimeItIsPressed()
    {
        var vm = await LoadedAsync();
        var low = vm.LowColumn;
        vm.LowColumn = vm.CloseColumn;
        vm.CloseColumn = low;

        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.True(vm.IsCheckFailed);
        Assert.Equal("Check failed: 2 of 2 rows cannot be read (the first one is line 2). Nothing was saved.", vm.CheckMessage);
        Assert.Empty(_service.Previews);

        await vm.CheckFileCommand.ExecuteAsync(null);
        Assert.True(vm.HasCheckMessage);
    }

    /// <summary>A file of <paramref name="rows"/> daily bars with a spare "Adj" column; the row at <paramref name="badLine"/> (a line of the file) cannot be read.</summary>
    private static string DailyCsv(int rows, int badLine = 0)
    {
        var text = new StringBuilder("Date,Open,High,Low,Close,Volume,Adj\n");
        for (int i = 0; i < rows; i++)
        {
            text.Append(new DateTime(2000, 1, 1).AddDays(i).ToString("yyyy-MM-dd")).Append(i + 2 == badLine ? ",oops,11,9,10.5,1000,9.5\n" : ",10,11,9,10.5,1000,9.5\n");
        }

        return text.ToString();
    }

    [Fact]
    public async Task CheckFile_WithABadRowBelowTheShownRows_NamesItsLine()
    {
        int badLine = UserTimeSeriesImportUiLayout.PreviewRowCount + 30;
        var vm = await LoadedAsync(DailyCsv(200, badLine), "late.csv");

        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.All(Rows(vm), row => Assert.True(row.IsValid));
        Assert.Equal($"Check failed: 1 of 200 rows cannot be read (the first one is line {badLine}). Nothing was saved.", vm.CheckMessage);
    }

    [Fact]
    public async Task ABadItemOfAJsonFile_IsNamedByItsNumber_NotByALine()
    {
        var vm = await LoadedAsync(
            """[{"Date":"2024-01-02","Open":10,"High":11,"Low":9,"Close":10.5},{"Date":"2024-01-03","Open":10,"High":11,"Low":12,"Close":10}]""", "bad.json");

        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.Equal("Check failed: 1 of 2 items cannot be read (the first one is item 2). Nothing was saved.", vm.CheckMessage);
        Assert.StartsWith("Item 2: ", vm.FooterMessage);
    }

    // The longest a held-back read may block: far more than the test needs, so a slow machine does not fail it and a broken run does not hang.
    private static readonly TimeSpan HeldReadLimit = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ALargeFile_IsReadAgainInTheBackground_CheckAndSaveWaitForIt_AndOnlyTheLatestChangeCounts()
    {
        var real = new UserSeriesImportParser();
        using var release = new ManualResetEventSlim(initialState: true);
        var parser = new Mock<IUserSeriesImportParser>();
        parser.Setup(p => p.ParseFileAsync(It.IsAny<string>(), It.IsAny<UserSeriesParseOptions>(), It.IsAny<CancellationToken>()))
            .Returns<string, UserSeriesParseOptions, CancellationToken>((path, options, token) => real.ParseFileAsync(path, options, token));
        parser.Setup(p => p.Parse(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<UserSeriesParseOptions>()))
            .Returns<ReadOnlyMemory<byte>, UserSeriesParseOptions>((content, options) => { release.Wait(HeldReadLimit); return real.Parse(content, options); });
        var vm = new UserTimeSeriesImportViewModel(_service, parser.Object, _dialog.Object, NullLogger<UserTimeSeriesImportViewModel>.Instance, null, new FixedTime());
        _created.Add(vm);
        vm.SymbolInput = "big";
        string content = DailyCsv(10_000);
        Assert.True(content.Length > UserTimeSeriesImportUiLayout.ImmediateReadMaxBytes);
        await ChooseAsync(vm, WriteFile("big.csv", content));
        Assert.True(vm.CheckFileCommand.CanExecute(null));

        release.Reset();
        Task first;
        try
        {
            vm.SkipInvalidRows = true; // returns at once although the read cannot finish yet
            first = vm.PendingRead;
            vm.CloseColumn = Column(vm, "Adj");

            Assert.False(first.IsCompleted);
            Assert.False(vm.CheckFileCommand.CanExecute(null));
            Assert.False(vm.ExecuteCommand.CanExecute(null));
            Assert.Equal("9.5", Rows(vm)[0].Close.Text); // the table already follows the heading
        }
        finally
        {
            release.Set(); // a failed assertion must not leave pool threads waiting
        }

        await Task.WhenAll(first, vm.PendingRead).WaitAsync(HeldReadLimit);

        Assert.True(vm.CheckFileCommand.CanExecute(null));
        await vm.CheckFileCommand.ExecuteAsync(null);
        Assert.All(_service.Previews.Single().Bars, bar => Assert.Equal(9.5m, bar.Close));
    }

    [Fact]
    public async Task CheckFile_WithRowsLeftOut_SaysSo()
    {
        var vm = await LoadedAsync("Date,Open,High,Low,Close\n2024-01-02,10,11,9,10.5\n2024-01-03,10,11,12,10\n");
        vm.SkipInvalidRows = true;

        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.True(vm.IsCheckPartial);
        Assert.Equal("Check passed: 1 rows can be saved (2024-01-02 to 2024-01-02). 1 rows that cannot be read will be left out.", vm.CheckMessage);
    }

    [Fact]
    public async Task CheckFile_RefusedByThePlan_ShowsTheReason()
    {
        _service.PlanOverride = _ => new UserSeriesImportPlan
        {
            CanApply = false,
            Errors = new[] { new UserSeriesRowError(0, UserSeriesErrorCode.SymbolExists, "USR-MYIDX is already registered.") },
        };
        var vm = await LoadedAsync();

        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.True(vm.IsCheckFailed);
        Assert.Equal("Check failed. Nothing was saved: USR-MYIDX is already registered.", vm.CheckMessage);
    }

    [Fact]
    public async Task AFileOfNumbersWithAnEmptyColumn_IsReadFromItsFirstRow_WithTheColumnsChosen()
    {
        var vm = await LoadedAsync("3126,3142,,3081,3081\n3110,3120,,3088,3096\n", "numbers.csv");

        Assert.True(vm.IsStartDateSelected);
        Assert.Equal(new int?[] { 0, 1, 3, 4 }, new[] { vm.OpenColumn, vm.HighColumn, vm.LowColumn, vm.CloseColumn }.Select(c => c?.Index));
        Assert.Equal(2, Rows(vm).Count);
        Assert.True(vm.ExecuteCommand.CanExecute(null));

        await vm.ExecuteCommand.ExecuteAsync(null);

        var bars = Assert.Single(_service.Imports).Bars;
        Assert.Equal(new[] { 3110m, 3126m }, bars.Select(b => b.Open)); // oldest first: the top row of the file is the newest
        Assert.Equal(new[] { 3096m, 3081m }, bars.Select(b => b.Close));
        Assert.Equal(new[] { Today.AddDays(-1), Today }, bars.Select(b => b.Timestamp));
    }

    [Fact]
    public async Task TheHeadingLists_OfferTheColumns_TheStartDateOnTheDateHeading_AndNoneOnTheVolumeHeading()
    {
        var vm = await LoadedAsync();

        Assert.Equal(new[] { "Date", "Open", "High", "Low", "Close", "Volume" }, vm.ColumnChoices.Select(c => c.Label));
        Assert.Equal(new[] { "Date", "Open", "High", "Low", "Close", "Volume", "Start Date" }, vm.DateColumnChoices.Select(c => c.Label));
        Assert.Equal(new[] { "(none)", "Date", "Open", "High", "Low", "Close", "Volume" }, vm.VolumeColumnChoices.Select(c => c.Label));
        Assert.True(vm.DateColumnChoices.Last().IsStartDate);
    }

    [Fact]
    public async Task ColumnsThatCannotBeRecognized_AreLeftUnselected_AndCheckStaysDisabledUntilTheyAreChosen()
    {
        var vm = await LoadedAsync(OddCsv, "odd.csv");

        Assert.Null(vm.OpenColumn);
        Assert.Null(vm.CloseColumn);
        Assert.False(vm.AreColumnsChosen);
        Assert.False(vm.CheckFileCommand.CanExecute(null));
        Assert.Equal(new[] { "Day", "A", "B", "C", "D", "E" }, vm.ColumnChoices.Select(c => c.Label));

        vm.DateColumn = Column(vm, "Day");
        vm.OpenColumn = Column(vm, "A");
        vm.HighColumn = Column(vm, "B");
        vm.LowColumn = Column(vm, "C");
        vm.CloseColumn = Column(vm, "D");
        vm.VolumeColumn = vm.VolumeColumnChoices.Single(c => c.Label == "E");

        Assert.True(vm.AreColumnsChosen);
        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Equal("1000", Rows(vm)[0].Volume.Text);
        Assert.Equal("10.5", Rows(vm)[0].Close.Text);
        Assert.True(vm.CheckFileCommand.CanExecute(null));
    }

    [Fact]
    public async Task ChangingAHeading_ReadsTheTableAgain()
    {
        var vm = await LoadedAsync();

        vm.CloseColumn = Column(vm, "Open");

        Assert.Equal("10", Rows(vm)[0].Close.Text);
        Assert.Equal("10.5", Rows(vm)[1].Close.Text);
    }

    [Fact]
    public async Task TwoHeadingsOnOneColumn_AreAProblemInTheFooter_AndCheckDoesNotPlan()
    {
        var vm = await LoadedAsync();

        vm.HighColumn = Column(vm, "Open");

        Assert.Equal("Two fields are mapped to the same column.", vm.FooterMessage);
        await vm.CheckFileCommand.ExecuteAsync(null);
        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Empty(_service.Previews);
    }

    [Fact]
    public async Task TheTable_ShowsAtMostThePreviewRowCount_AndTheWholeFileIsStillRead()
    {
        var text = new StringBuilder("Date,Open,High,Low,Close,Volume\n");
        int rows = UserTimeSeriesImportUiLayout.PreviewRowCount + 50;
        for (int i = 0; i < rows; i++) text.Append(new DateTime(2020, 1, 1).AddDays(i).ToString("yyyy-MM-dd")).Append(",10,11,9,10,1\n");
        var vm = await LoadedAsync(text.ToString(), "long.csv");

        Assert.Equal(UserTimeSeriesImportUiLayout.PreviewRowCount, Rows(vm).Count);
        await vm.CheckFileCommand.ExecuteAsync(null);
        Assert.Equal(rows, _service.Previews.Single().Bars.Count);
    }

    [Fact]
    public async Task AnUnreadableCell_IsShownInTheTable_AndTheFooterNamesTheLine()
    {
        var vm = await LoadedAsync(BadRowCsv, "bad.csv");

        Assert.Equal(3, Rows(vm).Count);
        Assert.False(Rows(vm)[1].IsValid);
        Assert.Equal("oops", Rows(vm)[1].Open.Text);
        Assert.False(Rows(vm)[1].Open.IsValid);
        Assert.StartsWith("Line 3: ", vm.FooterMessage);
        Assert.DoesNotContain("(+", vm.FooterMessage);
    }

    [Fact]
    public async Task SeveralProblems_ShowTheFirstOne_AndCountTheOthers()
    {
        string text = "Date,Open,High,Low,Close\n2024-01-02,x,11,9,10\n2024-01-03,x,11,9,10\n2024-01-04,x,11,9,10\n";
        var vm = await LoadedAsync(text, "many.csv");

        Assert.StartsWith("Line 2: ", vm.FooterMessage);
        Assert.EndsWith(" (+2)", vm.FooterMessage);
    }

    [Fact]
    public async Task SkipBadRows_LeavesTheBadRowOut_ShowsANote_AndAllowsTheCheck()
    {
        var vm = await LoadedAsync(BadRowCsv, "bad.csv");
        Assert.NotEqual(string.Empty, vm.FooterMessage);

        vm.SkipInvalidRows = true;

        Assert.Equal(string.Empty, vm.FooterMessage);
        Assert.Equal(new[] { "1 row(s) that could not be read were left out." }, vm.WarningLines);
        await vm.CheckFileCommand.ExecuteAsync(null);
        Assert.Equal(UserTimeSeriesImportState.Checked, vm.State);
        Assert.Equal(2, _service.Previews.Single().Bars.Count);
    }

    [Fact]
    public async Task TheFooterNeverDescribesAState_NotEvenWhileCheckingOrAfterTheCheck()
    {
        var vm = await CheckedAsync();

        Assert.Equal(string.Empty, vm.FooterMessage);
    }

    [Fact]
    public async Task ChoosingAnotherFile_ReplacesTheTableAndTheChoices()
    {
        var vm = await LoadedAsync();

        await ChooseAsync(vm, WriteFile("odd.csv", OddCsv));

        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.EndsWith("odd.csv", vm.FilePath);
        Assert.Equal(new[] { "Day", "A", "B", "C", "D", "E" }, vm.ColumnChoices.Select(c => c.Label));
        Assert.Null(vm.OpenColumn);
    }

    [Fact]
    public async Task ChoosingAnUnusableFileAfterAGoodOne_GoesBackToIdle()
    {
        var vm = await LoadedAsync();

        await ChooseAsync(vm, WriteFile("empty.csv", ""));

        Assert.Equal(UserTimeSeriesImportState.Idle, vm.State);
        Assert.Empty(Rows(vm));
        Assert.Empty(vm.ColumnChoices);
        Assert.NotEqual(string.Empty, vm.FooterMessage);
    }

    // ---- the start date and its notes -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AFileWithoutDates_SelectsTheStartDate_StartingToday_AndSaysSo()
    {
        var vm = await LoadedAsync(NoDateCsv, "nodate.csv");

        Assert.True(vm.IsStartDateSelected);
        Assert.Equal("Start Date", vm.DateColumn!.Label);
        Assert.Equal(Today, vm.StartDate);
        Assert.Equal(new[] { "2026-12-10", "2026-12-09", "2026-12-08" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Equal(new[] { "The file has no dates: the top row is dated 2026-12-10 and each row below it is one day earlier." }, vm.WarningLines);
        Assert.Equal(string.Empty, vm.FooterMessage);
        Assert.True(vm.CheckFileCommand.CanExecute(null));
    }

    [Fact]
    public async Task AnIntradayFile_SelectsTheStartDate_FromTheFirstDay_AndSaysSo()
    {
        var vm = await LoadedAsync(IntradayCsv, "intraday.csv");

        Assert.True(vm.IsStartDateSelected);
        Assert.Equal(new DateTime(2024, 3, 4), vm.StartDate);
        Assert.Equal(new[] { "2024-03-04", "2024-03-03", "2024-03-02" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Equal(new[] { "Intraday data is not supported yet: times were discarded. The top row is dated 2024-03-04 and each row below it is one day earlier." }, vm.WarningLines);
    }

    [Fact]
    public async Task ADailyFileWithATimeOfDay_KeepsItsDates_AndOnlySaysTheTimeWasDiscarded()
    {
        var vm = await LoadedAsync(TimedDailyCsv, "timed.csv");

        Assert.False(vm.IsStartDateSelected);
        Assert.Equal(new[] { "2024-03-04", "2024-03-05" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Equal(new[] { "Time of day was discarded." }, vm.WarningLines);
        await vm.CheckFileCommand.ExecuteAsync(null);
        Assert.False(_service.Previews.Single().ProvisionalDates);
    }

    [Fact]
    public async Task ChangingTheStartDate_MovesEveryGeneratedDate_AndTheNote()
    {
        var vm = await LoadedAsync(NoDateCsv, "nodate.csv");

        vm.StartDate = new DateTime(2025, 1, 30);

        Assert.Equal(new[] { "2025-01-30", "2025-01-29", "2025-01-28" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Contains("2025-01-30", Assert.Single(vm.WarningLines));
    }

    [Fact]
    public async Task ASelectionOfTheStartDate_OnAFileWithDates_GeneratesTheDates_AndGoingBackReadsThemAgain()
    {
        var vm = await LoadedAsync();
        Assert.Equal(new DateTime(2024, 1, 2), vm.StartDate); // the first day of the file

        vm.DateColumn = vm.DateColumnChoices.Single(c => c.IsStartDate);
        vm.StartDate = new DateTime(2030, 6, 1);

        Assert.True(vm.IsStartDateSelected);
        Assert.Equal(new[] { "2030-06-01", "2030-05-31" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Contains("The file has no dates", Assert.Single(vm.WarningLines));

        vm.DateColumn = Column(vm, "Date");

        Assert.False(vm.IsStartDateSelected);
        Assert.Equal(new[] { "2024-01-02", "2024-01-03" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Empty(vm.WarningLines);
    }

    [Fact]
    public async Task AStartDateOutsideTheAllowedRange_IsAProblemInTheFooter_AndTheCheckDoesNotPlan()
    {
        var vm = await LoadedAsync(NoDateCsv, "nodate.csv");

        vm.StartDate = new DateTime(2101, 1, 1);

        Assert.StartsWith("Line 2: Generated date 2101-01-01 is outside", vm.FooterMessage);
        await vm.CheckFileCommand.ExecuteAsync(null);
        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Empty(_service.Previews);
    }

    [Fact]
    public async Task OldestFirst_GivesTheStartDateToTheBottomRow_AndSaysSo()
    {
        var vm = await LoadedAsync(NoDateCsv, "nodate.csv");
        Assert.False(vm.OldestRowFirst);

        vm.OldestRowFirst = true;

        Assert.Equal(new[] { "2026-12-08", "2026-12-09", "2026-12-10" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Equal(new[] { "The file has no dates: the bottom row is dated 2026-12-10 and each row above it is one day earlier." }, vm.WarningLines);

        await vm.ExecuteCommand.ExecuteAsync(null);

        var bars = Assert.Single(_service.Imports).Bars;
        Assert.Equal(new[] { Today.AddDays(-2), Today.AddDays(-1), Today }, bars.Select(b => b.Timestamp));
        Assert.Equal(new[] { 10.5m, 11m, 11.5m }, bars.Select(b => b.Close)); // the file order is the time order
    }

    [Fact]
    public async Task OldestFirst_DatesTheShownRowsFromTheEndOfTheWholeFile()
    {
        var text = new StringBuilder("Open,High,Low,Close\n");
        int rows = UserTimeSeriesImportUiLayout.PreviewRowCount + 50;
        for (int i = 0; i < rows; i++) text.Append("10,11,9,10\n");
        var vm = await LoadedAsync(text.ToString(), "long.csv");

        vm.OldestRowFirst = true;

        Assert.Equal(Today.AddDays(-(rows - 1)).ToString("yyyy-MM-dd"), Rows(vm)[0].Date.Text);
        Assert.Equal(Today.AddDays(-50).ToString("yyyy-MM-dd"), Rows(vm)[^1].Date.Text);
    }

    [Fact]
    public async Task OldestFirst_OnAJsonFile_KeepsTheFileOrderInTheTable()
    {
        var vm = await LoadedAsync("""[{"Open":10,"High":11,"Low":9,"Close":10.5},{"Open":10.5,"High":12,"Low":10,"Close":11}]""", "nodate.json");

        vm.OldestRowFirst = true;

        Assert.Equal(new[] { "2026-12-09", "2026-12-10" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Equal(new[] { "10.5", "11" }, Rows(vm).Select(r => r.Close.Text));
    }

    [Fact]
    public async Task OldestFirst_IsClearedWhenAnotherFileIsChosen_AndChangingItDropsTheCheck()
    {
        var vm = await CheckedAsync(NoDateCsv, "nodate.csv");

        vm.OldestRowFirst = true;
        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Null(vm.Plan);

        await ChooseAsync(vm, WriteFile("second.csv", NoDateCsv));

        Assert.False(vm.OldestRowFirst);
    }

    [Fact]
    public async Task AClearedStartDate_MakesTheHeadingsIncomplete()
    {
        var vm = await LoadedAsync(NoDateCsv, "nodate.csv");

        vm.StartDate = null;

        Assert.False(vm.AreColumnsChosen);
        Assert.False(vm.CheckFileCommand.CanExecute(null));
    }

    // ---- Checking and Checked ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Check_RequiresAValidName_TheColumns_AndAFile()
    {
        var vm = Open();
        await ChooseAsync(vm, WriteFile("good.csv", GoodCsv));
        Assert.False(vm.CheckFileCommand.CanExecute(null)); // no name yet

        vm.SymbolInput = "bad name!";
        Assert.False(vm.CheckFileCommand.CanExecute(null));

        vm.SymbolInput = "fine";
        Assert.True(vm.CheckFileCommand.CanExecute(null));
    }

    [Fact]
    public async Task Check_PlansTheNewSeries_AndSaveBecomesAvailable()
    {
        var vm = await LoadedAsync(name: "  myidx ");

        var states = new List<UserTimeSeriesImportState>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.State)) states.Add(vm.State); };
        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.Equal(new[] { UserTimeSeriesImportState.Checking, UserTimeSeriesImportState.Checked }, states);
        UserSeriesImportRequest request = Assert.Single(_service.Previews);
        Assert.Equal("myidx", request.SymbolInput);
        Assert.Equal(UserSeriesImportMode.NewSeries, request.Mode);
        Assert.Equal(2, request.Bars.Count);
        Assert.Null(request.Metadata);
        Assert.Null(request.ExpectedFingerprint);
        Assert.False(request.ProvisionalDates);
        Assert.Equal(new UserSeriesInsertOptions(), request.InsertOptions);
        Assert.NotNull(vm.Plan);
        Assert.True(vm.ExecuteCommand.CanExecute(null));
        Assert.False(vm.CheckFileCommand.CanExecute(null)); // Checked is not Loaded
    }

    [Fact]
    public async Task APlanThatCannotBeApplied_GoesBackToLoaded_WithItsFirstReasonInTheFooter()
    {
        _service.PlanOverride = _ => new UserSeriesImportPlan
        {
            CanApply = false,
            Errors = new[]
            {
                new UserSeriesRowError(0, UserSeriesErrorCode.SymbolExists, "USR-MYIDX is already registered."),
                new UserSeriesRowError(2, UserSeriesErrorCode.DuplicateIncomingTimestamp, "Duplicate date."),
            },
        };
        var vm = await LoadedAsync();

        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Equal("USR-MYIDX is already registered. (+1)", vm.FooterMessage);
        Assert.Null(vm.Plan);
        Assert.True(vm.ExecuteCommand.CanExecute(null)); // Save checks again
        Assert.True(vm.CheckFileCommand.CanExecute(null));
    }

    [Fact]
    public async Task APlanProblemWithALine_IsPrefixedWithTheLine()
    {
        _service.PlanOverride = _ => new UserSeriesImportPlan
        {
            CanApply = false,
            Errors = new[] { new UserSeriesRowError(3, UserSeriesErrorCode.DuplicateIncomingTimestamp, "Date 2024-01-03 occurs twice.") },
        };
        var vm = await LoadedAsync();

        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.Equal("Line 3: Date 2024-01-03 occurs twice.", vm.FooterMessage);
    }

    [Fact]
    public async Task APlanThatThrows_GoesBackToLoaded_WithTheMessage()
    {
        _service.PlanOverride = _ => throw new InvalidOperationException("planner broke");
        var vm = await LoadedAsync();

        await vm.CheckFileCommand.ExecuteAsync(null);

        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Equal("planner broke", vm.FooterMessage);
    }

    [Fact]
    public async Task CancellingWhileChecking_GoesBackToLoaded_WithoutAMessage()
    {
        var started = new TaskCompletionSource();
        var gate = new TaskCompletionSource<UserSeriesImportPlan>();
        var service = new Mock<IUserSeriesImportService>();
        service.Setup(s => s.PreviewAsync(It.IsAny<UserSeriesImportRequest>(), It.IsAny<CancellationToken>()))
            .Returns<UserSeriesImportRequest, CancellationToken>(async (_, token) => { started.SetResult(); await gate.Task.WaitAsync(token); return new UserSeriesImportPlan(); });
        var vm = new UserTimeSeriesImportViewModel(service.Object, new UserSeriesImportParser(), _dialog.Object, NullLogger<UserTimeSeriesImportViewModel>.Instance, null, new FixedTime());
        _created.Add(vm);
        vm.SymbolInput = "x";
        await ChooseAsync(vm, WriteFile("good.csv", GoodCsv));

        Task check = vm.CheckFileCommand.ExecuteAsync(null);
        await started.Task;
        Assert.Equal(UserTimeSeriesImportState.Checking, vm.State);
        Assert.True(vm.IsBusy);
        vm.CancelCommand.Execute(null);
        await check;

        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Equal(string.Empty, vm.FooterMessage);
    }

    [Fact]
    public async Task EveryChangeOfAnInput_DropsTheCheck_AndGoesBackToLoaded()
    {
        Func<UserTimeSeriesImportViewModel, Action>[] changes =
        {
            vm => () => vm.SymbolInput = "other",
            vm => () => vm.SkipInvalidRows = true,
            vm => () => vm.CloseColumn = Column(vm, "Open"),
            vm => () => vm.DateColumn = vm.DateColumnChoices.Single(c => c.IsStartDate),
            vm => () => vm.VolumeColumn = vm.VolumeColumnChoices[0],
        };

        foreach (var change in changes)
        {
            var vm = await CheckedAsync();

            change(vm)();

            Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
            Assert.Null(vm.Plan);
        }
    }

    [Fact]
    public async Task ChangingTheStartDate_AfterTheCheck_AlsoDropsTheCheck()
    {
        var vm = await CheckedAsync(NoDateCsv, "nodate.csv");

        vm.StartDate = new DateTime(2027, 2, 2);

        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Null(vm.Plan);
    }

    [Fact]
    public async Task ChoosingAnotherFile_AfterTheCheck_GoesBackToLoaded()
    {
        var vm = await CheckedAsync();

        await ChooseAsync(vm, WriteFile("second.csv", GoodCsv));

        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Null(vm.Plan);
    }

    // ---- Saving and Saved -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Save_SendsTheCheckedPlansFingerprint_AndCloses()
    {
        var vm = await CheckedAsync();
        bool? closed = null;
        vm.CloseAction = result => closed = result;
        var states = new List<UserTimeSeriesImportState>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.State)) states.Add(vm.State); };

        await vm.ExecuteCommand.ExecuteAsync(null);

        Assert.Equal(new[] { UserTimeSeriesImportState.Saving, UserTimeSeriesImportState.Saved }, states);
        UserSeriesImportRequest request = Assert.Single(_service.Imports);
        Assert.Equal("MYIDX", request.SymbolInput);
        Assert.Equal(UserSeriesImportMode.NewSeries, request.Mode);
        Assert.Equal(_service.Fingerprint, request.ExpectedFingerprint);
        Assert.Null(request.Metadata);
        Assert.False(request.ProvisionalDates);
        Assert.Equal(2, request.Bars.Count);
        Assert.Equal("USR-MYIDX", vm.Result!.Symbol);
        Assert.False(vm.Result.HasWarning);
        Assert.True(closed);
        Assert.False(vm.CancelCommand.CanExecute(null));
        Assert.False(vm.ChooseFileCommand.CanExecute(null));
    }

    [Fact]
    public async Task Save_OfGeneratedDates_MarksTheRequestProvisional()
    {
        var vm = await CheckedAsync(NoDateCsv, "nodate.csv");

        await vm.ExecuteCommand.ExecuteAsync(null);

        UserSeriesImportRequest request = Assert.Single(_service.Imports);
        Assert.True(request.ProvisionalDates);
        Assert.Equal(new[] { Today.AddDays(-2), Today.AddDays(-1), Today }, request.Bars.Select(b => b.Timestamp));
        Assert.Equal(request.Bars.Count, _service.Previews.Single().Bars.Count);
        Assert.True(_service.Previews.Single().ProvisionalDates);
    }

    [Fact]
    public async Task Save_OfAnIntradayFile_StoresOneDayPerRow_AsProvisional()
    {
        var vm = await CheckedAsync(IntradayCsv, "intraday.csv");

        await vm.ExecuteCommand.ExecuteAsync(null);

        UserSeriesImportRequest request = Assert.Single(_service.Imports);
        Assert.True(request.ProvisionalDates);
        Assert.Equal(new[] { new DateTime(2024, 3, 2), new DateTime(2024, 3, 3), new DateTime(2024, 3, 4) }, request.Bars.Select(b => b.Timestamp));
    }

    [Theory]
    [InlineData(UserSeriesImportStatus.SucceededRegistryFailed)]
    [InlineData(UserSeriesImportStatus.SucceededMetadataFailed)]
    public async Task ASaveThatNeedsASecondTry_StillCloses_AndCarriesAWarning(UserSeriesImportStatus status)
    {
        _service.ImportOverride = (request, _) => Task.FromResult(new UserSeriesImportResult { Status = status, Symbol = "USR-MYIDX", Merge = new UserSeriesMergePreview { CanApply = true, ResultCount = 2 } });
        var vm = await CheckedAsync();
        bool? closed = null;
        vm.CloseAction = result => closed = result;

        await vm.ExecuteCommand.ExecuteAsync(null);

        Assert.Equal(UserTimeSeriesImportState.Saved, vm.State);
        Assert.True(vm.Result!.HasWarning);
        Assert.True(closed);
    }

    [Theory]
    [InlineData(UserSeriesImportStatus.Rejected)]
    [InlineData(UserSeriesImportStatus.RolledBack)]
    public async Task AFailedSave_GoesBackToLoaded_WithTheReasonInTheFooter_AndNothingIsReturned(UserSeriesImportStatus status)
    {
        _service.ImportOverride = (request, _) => Task.FromResult(new UserSeriesImportResult
        {
            Status = status,
            Errors = new[] { new UserSeriesRowError(0, UserSeriesErrorCode.ExistingSeriesChanged, "The stored series changed.") },
        });
        var vm = await CheckedAsync();
        bool? closed = null;
        vm.CloseAction = result => closed = result;

        await vm.ExecuteCommand.ExecuteAsync(null);

        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Equal("The stored series changed.", vm.FooterMessage);
        Assert.Null(vm.Result);
        Assert.Null(closed);
        Assert.Null(vm.Plan);
        Assert.True(vm.ExecuteCommand.CanExecute(null)); // the next save plans again
        Assert.True(vm.CheckFileCommand.CanExecute(null)); // the next check plans again
    }

    [Fact]
    public async Task AFailedSaveWithoutReasons_UsesTheStandardSentence()
    {
        _service.ImportOverride = (request, _) => Task.FromResult(new UserSeriesImportResult { Status = UserSeriesImportStatus.RolledBack });
        var vm = await CheckedAsync();

        await vm.ExecuteCommand.ExecuteAsync(null);

        Assert.StartsWith("The weekly and monthly files could not be written", vm.FooterMessage);
    }

    [Fact]
    public async Task ASaveThatThrows_GoesBackToLoaded_WithTheMessage()
    {
        _service.ImportOverride = (request, _) => throw new InvalidOperationException("disk gone");
        var vm = await CheckedAsync();

        await vm.ExecuteCommand.ExecuteAsync(null);

        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Equal("disk gone", vm.FooterMessage);
    }

    [Fact]
    public async Task WhileSaving_EveryOtherEventIsIgnored_AndCancelCancelsTheRun()
    {
        var started = new TaskCompletionSource();
        _service.ImportOverride = async (request, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new UserSeriesImportResult();
        };
        var vm = await CheckedAsync();

        Task save = vm.ExecuteCommand.ExecuteAsync(null);
        await started.Task;
        Assert.Equal(UserTimeSeriesImportState.Saving, vm.State);
        Assert.True(vm.IsBusy);

        vm.SymbolInput = "changed";
        vm.SkipInvalidRows = true;
        vm.CloseColumn = Column(vm, "Open");
        Assert.Equal(UserTimeSeriesImportState.Saving, vm.State);
        Assert.False(vm.ChooseFileCommand.CanExecute(null));
        Assert.False(vm.CheckFileCommand.CanExecute(null));
        Assert.False(vm.ExecuteCommand.CanExecute(null));
        Assert.True(vm.CancelCommand.CanExecute(null)); // Cancel stops the run, it does not close

        vm.CancelCommand.Execute(null);
        await save;

        Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        Assert.Null(vm.Result);
        Assert.Equal(string.Empty, vm.FooterMessage);
    }

    // ---- Cancel and closing ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Cancel_WhenNothingRuns_ClosesWithoutAResult_InEveryIdleState()
    {
        foreach (bool load in new[] { false, true })
        {
            var vm = load ? await LoadedAsync() : Open();
            bool? closed = null;
            vm.CloseAction = result => closed = result;

            vm.CancelCommand.Execute(null);

            Assert.False(closed);
            Assert.Null(vm.Result);
        }
    }

    [Fact]
    public async Task Dispose_CancelsARunningImport()
    {
        CancellationToken seen = default;
        var started = new TaskCompletionSource();
        _service.ImportOverride = async (request, token) =>
        {
            seen = token;
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new UserSeriesImportResult();
        };
        var vm = await CheckedAsync();

        Task save = vm.ExecuteCommand.ExecuteAsync(null);
        await started.Task;
        vm.Dispose();
        await save;

        Assert.True(seen.IsCancellationRequested);
        vm.Dispose(); // a second call is harmless
    }

    // ---- read-only storage -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void InReadOnlyMode_NothingCanBeChosenCheckedOrSaved_AndTheFooterSaysWhy()
    {
        var vm = Open(ReadOnlyState());

        Assert.False(vm.IsStorageWritable);
        Assert.NotNull(vm.StorageDisabledToolTip);
        Assert.Equal(vm.StorageDisabledToolTip, vm.FooterMessage);
        Assert.False(vm.ChooseFileCommand.CanExecute(null));
        Assert.False(vm.CheckFileCommand.CanExecute(null));
        Assert.False(vm.ExecuteCommand.CanExecute(null));
        Assert.True(vm.CancelCommand.CanExecute(null)); // the dialog can still be closed
    }

    // ---- JSON ---------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AJsonFile_ShowsItsBars_WithoutColumnLists_AndTheDateKeyOrTheStartDate()
    {
        var vm = await LoadedAsync(
            """[{"Date":"2024-01-02","Open":10,"High":11,"Low":9,"Close":10.5,"Volume":100},{"Date":"2024-01-03","Open":10.5,"High":12,"Low":10,"Close":11}]""",
            "bars.json");

        Assert.True(vm.IsJson);
        Assert.All(vm.FileColumns.Skip(1), column => Assert.False(column.HasRoleList)); // only the Date column of a JSON file has a list
        Assert.False(vm.IsStartDateSelected);
        Assert.Equal(new[] { "Date", "Start Date" }, vm.DateColumnChoices.Select(c => c.Label));
        Assert.Equal(new[] { "2024-01-02", "2024-01-03" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Equal("100", Rows(vm)[0].Volume.Text);
        Assert.True(vm.CheckFileCommand.CanExecute(null));

        vm.DateColumn = vm.DateColumnChoices.Single(c => c.IsStartDate);
        vm.StartDate = new DateTime(2025, 5, 5);

        Assert.Equal(new[] { "2025-05-05", "2025-05-04" }, Rows(vm).Select(r => r.Date.Text));
    }

    [Fact]
    public async Task AJsonFileWithoutADateKey_SelectsTheStartDate_AndSaysSo()
    {
        var vm = await LoadedAsync("""[{"Open":10,"High":11,"Low":9,"Close":10.5},{"Open":10.5,"High":12,"Low":10,"Close":11}]""", "nodate.json");

        Assert.True(vm.IsStartDateSelected);
        Assert.Equal(Today, vm.StartDate);
        Assert.Equal(new[] { "2026-12-10", "2026-12-09" }, Rows(vm).Select(r => r.Date.Text));
        Assert.Single(vm.WarningLines);
        await vm.CheckFileCommand.ExecuteAsync(null);
        Assert.True(_service.Previews.Single().ProvisionalDates);
    }

    // ---- messages -----------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(UserSeriesImportStatus.Succeeded, "USR-A was imported (3 bars).")]
    [InlineData(UserSeriesImportStatus.SucceededMetadataFailed, "USR-A was imported (3 bars), but its metadata could not be saved. Import the metadata again on its own.")]
    [InlineData(UserSeriesImportStatus.SucceededRegistryFailed, "USR-A was imported (3 bars), but the registry could not be updated. Import it again to finish.")]
    public void TheSuccessSentence_NamesTheSeriesAndTheBarCount(UserSeriesImportStatus status, string expected)
    {
        var result = new UserSeriesImportResult { Status = status, Symbol = "USR-A", Merge = new UserSeriesMergePreview { ResultCount = 3 } };

        Assert.Equal(expected, UserTimeSeriesImportViewModel.DescribeSuccess(result));
    }

    [Fact]
    public void TheNewLocaleKeys_ExistInBothLanguages_AndTheOldOnesAreGone()
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "StockAnalyzer.Avalonia", "Resources", "Locales"));
        string[] required =
        {
            "UserSeriesImport_Btn_Save", "UserSeriesImport_Name_Label", "UserSeriesImport_File_Choose", "UserSeriesImport_Policy_Skip", "UserSeriesImport_Run_Check",
            "UserSeriesImport_Column_StartDate", "UserSeriesImport_Column_None", "UserSeriesImport_Warn_TimeDiscarded", "UserSeriesImport_Warn_Intraday",
            "UserSeriesImport_Warn_NoDate", "UserSeriesImport_Footer_More",
        };
        string[] removedPrefixes = { "UserSeriesImport_Section_", "UserSeriesImport_Mode_", "UserSeriesImport_State_", "UserSeriesImport_Position_", "UserSeriesImport_Metadata_", "UserSeriesImport_Name_Help", "UserSeriesImport_Name_Watermark", "UserSeriesImport_Btn_Import" };
        var keySets = new List<string[]>();
        foreach (string language in new[] { "en", "ja" })
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root, language + ".json")));
            string[] keys = document.RootElement.EnumerateObject().Select(p => p.Name).Where(k => k.StartsWith("UserSeriesImport_", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            keySets.Add(keys);
            Assert.All(required, key => Assert.Contains(key, keys));
            Assert.All(removedPrefixes, prefix => Assert.DoesNotContain(keys, k => k.StartsWith(prefix, StringComparison.Ordinal)));
        }

        Assert.Equal(keySets[0], keySets[1]);
    }
}
