using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Controls;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.UserSeries;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// The Import Time Series window: one panel without a sidebar or section headings, the top row, the table whose headings are lists of the columns, the start date,
/// the one-line footer and the footer order [Save] [Cancel] (SA_UI_SUBWINDOW_STANDARD 1.1 exception), Escape and visible scrollbars, and that the dialog resolves from the container.
/// The view model is covered by <c>UserTimeSeriesImportViewModelTests</c>.
/// </summary>
// Re-initializes the shared static LocalizationManager.Instance (see LocalizationSharedStateCollection.cs).
[Collection("LocalizationSharedState")]
public sealed class UserTimeSeriesImportWindowTests : IDisposable
{
    private const string GoodCsv = "Date,Open,High,Low,Close,Volume\n2024-01-02,10,11,9,10.5,1000\n2024-01-03,10.5,12,10,11,1200\n";
    private const string NoDateCsv = "Open,High,Low,Close\n10,11,9,10.5\n10.5,12,10,11\n";
    private const string ExportCsv = "date,open,high,low,close,volume,adj_close,dividends,stock_splits\n2026-09-04,3126.0,3142.0,3081.0,3081.0,21768900,3029.4,0.0,0.0\n2026-09-07,3110.0,3120.0,3088.0,3096.0,12938800,3044.1,0.0,0.0\n";
    private const string JsonBars = "[{\"date\":\"2024-01-02\",\"open\":10,\"high\":11,\"low\":9,\"close\":10.5,\"volume\":1000},{\"date\":\"2024-01-03\",\"open\":10.5,\"high\":12,\"low\":10,\"close\":11,\"volume\":1200}]";

    private const string NoVolumeCsv = "Date,Open,High,Low,Close\n2024-01-02,10,11,9,10.5\n2024-01-03,10.5,12,10,11\n";
    private const string NumbersCsv = "3126,3142,,3081,3081\n3110,3120,,3088,3096\n";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sa_us_window_" + Guid.NewGuid().ToString("N"));

    public UserTimeSeriesImportWindowTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static UserTimeSeriesImportViewModel NewViewModel(IUserSeriesImportService? service = null, string? chosenFile = null)
    {
        LocalizationManager.Instance.Initialize("en");
        var dialog = new Mock<IDialogService>();
        dialog.Setup(d => d.ShowOpenFileDialogAsync(It.IsAny<string>(), It.IsAny<string[]?>())).ReturnsAsync(chosenFile);
        return new UserTimeSeriesImportViewModel(
            service ?? new Mock<IUserSeriesImportService>().Object, new UserSeriesImportParser(), dialog.Object, NullLogger<UserTimeSeriesImportViewModel>.Instance);
    }

    private string WriteFile(string name, string content)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static T ById<T>(Window window, string automationId) where T : Control =>
        window.GetLogicalDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == automationId);

    private static T VisualById<T>(Window window, string automationId) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == automationId);

    private static void Pump() => FooterOrderStandardTests.Pump();

    /// <summary>
    /// The scroll bars that stay visible fade in over real time; headless pointer input waits for every animation to end and gives up first. The fades are cut off here.
    /// </summary>
    /// <summary>Runs pointer input that may start an animation the headless wait cannot see the end of; the input itself has been delivered by then.</summary>
    private static void IgnoringUnfinishedAnimations(Action input)
    {
        try { input(); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("job loop", StringComparison.Ordinal)) { }
    }

    private static void EndAnimations(Window window)
    {
        var noFades = new Style(x => x.Is<Control>());
        noFades.Setters.Add(new Setter(Animatable.TransitionsProperty, null));
        window.Styles.Add(noFades);
        foreach (var visual in window.GetVisualDescendants().OfType<Control>()) visual.Transitions = null;
        Pump();
    }

    private static double X(Window window, Control control) => control.TranslatePoint(new Point(0, 0), window)!.Value.X;

    [AvaloniaFact]
    public void TheWindowHasTheFrameOfTheStandard_AndSaveIsPrimaryAndLeftOfCancel()
    {
        using var vm = NewViewModel();
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();

            Assert.Equal("Import Time Series", window.Title);
            Assert.Equal(UserTimeSeriesImportUiLayout.WindowWidth, window.Width);
            Assert.Equal(UserTimeSeriesImportUiLayout.WindowHeight, window.Height);
            Assert.Equal(UserTimeSeriesImportUiLayout.MinimumWidth, window.MinWidth);
            Assert.Equal(UserTimeSeriesImportUiLayout.MinimumHeight, window.MinHeight);

            var save = ById<Button>(window, "UserSeriesImport_Save");
            var cancel = ById<Button>(window, "UserSeriesImport_Cancel");
            Assert.Equal("Save", save.Content);
            Assert.Equal(LocalizationManager.Instance["Btn_Cancel"], cancel.Content);
            Assert.True(save.IsDefault);
            Assert.Same(vm.ExecuteCommand, save.Command);
            Assert.Same(vm.CancelCommand, cancel.Command);
            FooterOrderStandardTests.AssertPrimaryFirst(window, save, cancel);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ThereIsOnePanel_NoSidebar_NoSectionHeadings_NoHelpTip_AndNoStatusLine()
    {
        using var vm = NewViewModel();
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();

            Assert.Empty(window.GetLogicalDescendants().OfType<ListBox>());
            Assert.Empty(window.GetLogicalDescendants().OfType<RadioButton>());
            Assert.Empty(window.GetLogicalDescendants().OfType<HelpTip>());
            string[] ids = window.GetLogicalDescendants().OfType<Control>().Select(AutomationProperties.GetAutomationId).Where(id => !string.IsNullOrEmpty(id)).ToArray()!;
            Assert.DoesNotContain(ids, id => id.StartsWith("UserSeriesImport_Section_", StringComparison.Ordinal) || id.StartsWith("UserSeriesImport_Panel_", StringComparison.Ordinal));
            Assert.DoesNotContain("UserSeriesImport_Status", ids);
            Assert.DoesNotContain("UserSeriesImport_Execute", ids);
            Assert.Single(window.GetLogicalDescendants().OfType<DataGrid>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void TheTopRowHoldsTheNameAndSkipBadRows_AndTheFooterHoldsImportCheckFileSaveCancel_InThatOrder()
    {
        using var vm = NewViewModel();
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();

            var name = ById<TextBox>(window, "UserSeriesImport_Name");
            var choose = ById<Button>(window, "UserSeriesImport_ChooseFile");
            var skip = ById<CheckBox>(window, "UserSeriesImport_SkipInvalid");
            var check = ById<Button>(window, "UserSeriesImport_CheckFile");

            Assert.Equal("File Name", window.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Text == "File Name").Text);
            Assert.Null(name.Watermark);
            Assert.Equal("Import", choose.Content);
            Assert.Equal("Skip Bad Rows", skip.Content);
            Assert.Equal("Check File", check.Content);
            Assert.Same(vm.ChooseFileCommand, choose.Command);
            Assert.Same(vm.CheckFileCommand, check.Command);
            Assert.True(X(window, name) < X(window, skip));

            var save = ById<Button>(window, "UserSeriesImport_Save");
            var cancel = ById<Button>(window, "UserSeriesImport_Cancel");
            Button[] footer = { choose, check, save, cancel };
            double[] left = footer.Select(button => X(window, button)).ToArray();
            double[] middle = footer.Select(button => button.TranslatePoint(new Point(0, button.Bounds.Height / 2), window)!.Value.Y).ToArray();
            for (int i = 1; i < footer.Length; i++)
            {
                Assert.True(left[i] >= left[i - 1] + footer[i - 1].Bounds.Width, $"button {i} is right of button {i - 1}: {string.Join(", ", left)}");
                Assert.True(Math.Abs(middle[i] - middle[0]) < 4, $"the four buttons are on one line: {string.Join(", ", middle)}");
            }

            Assert.True(middle[0] > name.TranslatePoint(new Point(0, 0), window)!.Value.Y + 100, "the buttons are in the footer, not in the top row");

            vm.SymbolInput = "nikkei";
            Pump();
            Assert.Equal("USR-NIKKEI", ById<TextBlock>(window, "UserSeriesImport_ResolvedSymbol").Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task TheTopRow_IsFileName_StartDate_SkipBadRows_OldestFirst_CloseInsideAField_AndFarBetweenFields()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("nodate.csv", NoDateCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();

            var nameLabel = ById<TextBlock>(window, "UserSeriesImport_NameLabel");
            var name = ById<TextBox>(window, "UserSeriesImport_Name");
            var skip = ById<CheckBox>(window, "UserSeriesImport_SkipInvalid");
            double Gap(Control left, Control right) => X(window, right) - (X(window, left) + left.Bounds.Width);

            // No start date yet: the hidden field leaves no space of its own behind.
            Assert.Equal(UserTimeSeriesImportUiLayout.FieldSpacing, Gap(name, skip), 1.0);

            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            var dateLabel = ById<TextBlock>(window, "UserSeriesImport_StartDateLabel");
            var date = ById<CalendarDatePicker>(window, "UserSeriesImport_StartDate");
            var oldest = ById<CheckBox>(window, "UserSeriesImport_OldestFirst");

            Assert.Equal(UserTimeSeriesImportUiLayout.FieldLabelSpacing, Gap(nameLabel, name), 1.0);
            Assert.Equal(UserTimeSeriesImportUiLayout.FieldLabelSpacing, Gap(dateLabel, date), 1.0);
            Assert.Equal(UserTimeSeriesImportUiLayout.FieldSpacing, Gap(name, dateLabel), 1.0);
            Assert.Equal(UserTimeSeriesImportUiLayout.FieldSpacing, Gap(date, skip), 1.0);
            Assert.Equal(UserTimeSeriesImportUiLayout.FieldSpacing, Gap(skip, oldest), 1.0);

            Control[] row = { nameLabel, name, dateLabel, date, skip, oldest };
            double[] middle = row.Select(c => c.TranslatePoint(new Point(0, c.Bounds.Height / 2), window)!.Value.Y).ToArray();
            Assert.All(middle, y => Assert.True(Math.Abs(y - middle[1]) < 4, $"on one line: {string.Join(", ", middle)}"));
            Assert.True(X(window, oldest) + oldest.Bounds.Width <= window.Bounds.Width, "the row ends inside the window");

            window.Width = UserTimeSeriesImportUiLayout.MinimumWidth; // too narrow for one row with the wide headless font: it wraps, never cuts off
            Pump();
            Assert.All(row, c => Assert.True(X(window, c) + c.Bounds.Width <= window.Bounds.Width, $"{c.GetType().Name} ends inside the narrowest window"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task TheTable_ShowsEveryColumnOfTheFile_WithOnlyAListAbove_AndTheTopRowInTheTable()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("export.csv", ExportCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            var grid = window.GetLogicalDescendants().OfType<DataGrid>().Single();
            Assert.Equal(9, grid.Columns.Count); // the six values and the three columns the importer does not read
            Assert.True(grid.IsReadOnly);
            Assert.Equal(3, grid.ItemsSource!.Cast<object>().Count()); // the file's top row and its two bars

            string[] names = { "Date", "Open", "High", "Low", "Close", "Volume", "Adj_close", "Dividends", "Stock_splits" };
            Assert.True(vm.TableRows[0].IsNameRow);
            Assert.Equal(names, vm.TableRows[0].Cells.Select(c => c.Text));
            Assert.False(vm.TableRows[1].IsNameRow);

            string[] roles = { "Date", "Open", "High", "Low", "Close", "Volume", "(none)", "(none)", "(none)" };
            for (int i = 0; i < roles.Length; i++)
            {
                var content = ((Panel)grid.Columns[i].Header!).Children;
                var combo = content.OfType<ComboBox>().Single();
                Assert.DoesNotContain(content, c => c is TextBlock); // nothing but the list above the column
                Assert.Equal("UserSeriesImport_ColumnList_" + i, AutomationProperties.GetAutomationId(combo));
                Assert.Equal(7, combo.ItemCount); // (none), Date, Open, High, Low, Close, Volume
                Assert.Equal(roles[i], ((UserSeriesRoleChoice)combo.SelectedItem!).Label);
            }

            var all = VisualById<ComboBox>(window, "UserSeriesImport_ColumnList_0").ItemsSource!.Cast<UserSeriesRoleChoice>().Select(r => r.Label).ToArray();
            Assert.Equal(new[] { "(none)", "Date", "Open", "High", "Low", "Close", "Volume" }, all);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task TheColumns_StartWithOneWidth_CanBeResized_AndTheTableScrollsSideways()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("export.csv", ExportCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            Assert.Equal(920.0, window.Width);
            Assert.Equal(820.0, window.MinWidth);
            var grid = window.GetLogicalDescendants().OfType<DataGrid>().Single();
            Assert.True(grid.CanUserResizeColumns);
            Assert.All(grid.Columns, column => Assert.Equal(UserTimeSeriesImportUiLayout.ColumnWidth, column.ActualWidth));
            var horizontal = grid.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Name == "PART_HorizontalScrollbar");
            Assert.True(horizontal.IsVisible); // nine columns do not fit; they are not squeezed

            grid.Columns[1].Width = new DataGridLength(200);
            Pump();
            Assert.Equal(200.0, grid.Columns[1].ActualWidth);
            Assert.Equal(UserTimeSeriesImportUiLayout.ColumnWidth, grid.Columns[0].ActualWidth);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(GoodCsv)]
    [InlineData(NoVolumeCsv)]
    public async Task EveryColumnBorder_CanBeDraggedFromBothSides_AndTheDragEndsWhenTheButtonIsReleased(string csv)
    {
        using var vm = NewViewModel(chosenFile: WriteFile("resize.csv", csv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            var grid = window.GetLogicalDescendants().OfType<DataGrid>().Single();
            EndAnimations(window);
            var problems = new List<string>();
            for (int column = 0; column < 5; column++)
            {
                // From the right end of the column's own heading, then from the left end of the next one.
                foreach (bool fromNextHeading in new[] { false, true })
                {
                    var headers = window.GetVisualDescendants().OfType<DataGridColumnHeader>().Where(h => h.Content is Panel).OrderBy(h => X(window, h)).ToList();
                    DataGridColumnHeader header = headers[fromNextHeading ? column + 1 : column];
                    Point edge = header.TranslatePoint(new Point(fromNextHeading ? 2 : header.Bounds.Width - 2, header.Bounds.Height / 2), window)!.Value;
                    double before = grid.Columns[column].ActualWidth;

                    window.MouseMove(edge);
                    window.MouseDown(edge, MouseButton.Left);
                    window.MouseMove(edge.WithX(edge.X - 20), RawInputModifiers.LeftMouseButton);
                    string where = $"column {column} from {(fromNextHeading ? "the next heading" : "its own heading")}";
                    IgnoringUnfinishedAnimations(() => window.MouseUp(edge.WithX(edge.X - 20), MouseButton.Left));
                    foreach (ComboBox open in window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsDropDownOpen).ToList())
                    {
                        problems.Add($"{where}: releasing the drag opened a list");
                        open.IsDropDownOpen = false;
                        Thread.Sleep(500);
                    }

                    Pump();
                    double dragged = grid.Columns[column].ActualWidth;
                    IgnoringUnfinishedAnimations(() => window.MouseMove(edge.WithX(edge.X + 30))); // the button is up: nothing may follow the pointer
                    Pump();
                    double afterRelease = grid.Columns[column].ActualWidth;

                    if (Math.Abs(dragged - (before - 20)) > 1) problems.Add($"{where}: {before} became {dragged}");
                    if (Math.Abs(afterRelease - dragged) > 1) problems.Add($"{where}: follows after release, {dragged} became {afterRelease}");
                    grid.Columns[column].Width = new DataGridLength(UserTimeSeriesImportUiLayout.ColumnWidth);
                    Pump();
                }
            }

            Assert.True(problems.Count == 0, string.Join(" | ", problems));
            Assert.False(vm.FileColumns.Any(c => c.HasRoleList && c.SelectedRole is null));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task EveryList_SpansItsColumn_TheSixValuesFitTheWindow_AndTheCellsAreRightAligned()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("good.csv", GoodCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            var grid = window.GetLogicalDescendants().OfType<DataGrid>().Single();
            double gridRight = X(window, grid) + grid.Bounds.Width;
            var headers = window.GetVisualDescendants().OfType<DataGridColumnHeader>().Where(h => h.Content is Panel).ToList(); // not the filler headers of the grid
            Assert.Equal(6, headers.Count);
            for (int i = 0; i < 6; i++)
            {
                var combo = VisualById<ComboBox>(window, "UserSeriesImport_ColumnList_" + i);
                double left = X(window, combo) - X(window, headers[i]);
                double right = X(window, headers[i]) + headers[i].Bounds.Width - (X(window, combo) + combo.Bounds.Width);
                Assert.True(left < 2, $"column {i}: gap at the left {left}");
                Assert.True(right < 4, $"column {i}: gap at the right {right}");
                Assert.True(X(window, combo) + combo.Bounds.Width <= gridRight, $"column {i} is cut off");
            }

            var cells = grid.GetVisualDescendants().OfType<DataGridCell>().SelectMany(c => c.GetVisualDescendants().OfType<TextBlock>()).Where(t => t.Text == "10.5").ToList();
            Assert.NotEmpty(cells);
            Assert.All(cells, t => Assert.Equal(global::Avalonia.Media.TextAlignment.Right, t.TextAlignment));
            Assert.Equal(DataGridGridLinesVisibility.All, grid.GridLinesVisibility);
            Assert.All(headers.Take(5), header => Assert.True(header.AreSeparatorsVisible)); // the last heading has none: the table frame ends there
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AFileOfNumbers_HidesItsEmptyColumn_FillsUpToSixColumns_AndPutsTheStartDateRightOfCheckFile()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("numbers.csv", NumbersCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            vm.SymbolInput = "7203-T";
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            // The generated dates, the four columns that hold something (not the empty third one), and one blank column.
            var grid = window.GetLogicalDescendants().OfType<DataGrid>().Single();
            Assert.Equal(new[] { UserSeriesFileColumn.GeneratedDateIndex, 0, 1, 3, 4, UserSeriesFileColumn.BlankIndex }, vm.FileColumns.Select(c => c.Index));
            Assert.Equal(6, grid.Columns.Count);
            Assert.Equal(new[] { "Open", "High", "Low", "Close" }, vm.FileColumns.Skip(1).Take(4).Select(c => c.SelectedRole!.Label));
            Assert.Equal(2, vm.TableRows.Count); // the first row is data, not names
            Assert.Equal("3126", vm.TableRows[0].Cells[1].Text);
            Assert.Equal(string.Empty, vm.TableRows[0].Cells[5].Text);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<DataGridColumnHeader>().SelectMany(h => h.GetVisualDescendants().OfType<TextBlock>()), t => t.Text == "3126");

            var skipBox = ById<CheckBox>(window, "UserSeriesImport_SkipInvalid");
            var panel = ById<StackPanel>(window, "UserSeriesImport_StartDatePanel");
            var picker = ById<CalendarDatePicker>(window, "UserSeriesImport_StartDate");
            Assert.True(panel.IsVisible);
            Assert.True(X(window, skipBox) >= X(window, panel) + panel.Bounds.Width, "the start date is left of Skip Bad Rows");
            double centerOfSkip = skipBox.TranslatePoint(new Point(0, skipBox.Bounds.Height / 2), window)!.Value.Y;
            double centerOfPanel = panel.TranslatePoint(new Point(0, panel.Bounds.Height / 2), window)!.Value.Y;
            Assert.True(Math.Abs(centerOfSkip - centerOfPanel) < 4, $"on one line: {centerOfSkip} and {centerOfPanel}");

            var oldest = ById<CheckBox>(window, "UserSeriesImport_OldestFirst");
            Assert.Equal("Oldest First", oldest.Content);
            Assert.False(oldest.IsChecked);
            Assert.True(X(window, oldest) >= X(window, picker) + picker.Bounds.Width, "the order check box is right of the start date");
            oldest.IsChecked = true;
            Pump();
            Assert.True(vm.OldestRowFirst);
            Assert.Equal(vm.StartDate!.Value.ToString("yyyy-MM-dd"), vm.TableRows[^1].Cells[0].Text); // the bottom row now has the start date
            oldest.IsChecked = false;
            Pump();
            Assert.Equal(CalendarDatePickerFormat.Custom, picker.SelectedDateFormat);
            Assert.Equal("yyyy-MM-dd", picker.CustomDateFormatString);
            var button = picker.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_Button");
            Assert.Single(button.GetVisualDescendants().OfType<PathIcon>()); // a calendar icon, not today's day number
            Assert.Empty(button.GetVisualDescendants().OfType<TextBlock>());

            Assert.True(ById<Button>(window, "UserSeriesImport_Save").IsEffectivelyEnabled); // without Check File

            var label = ById<TextBlock>(window, "UserSeriesImport_StartDateLabel");
            var nameLabel = ById<TextBlock>(window, "UserSeriesImport_NameLabel"); // both are headings of an input box
            Assert.Equal("Start Date", label.Text);
            Assert.Equal(nameLabel.FontSize, label.FontSize);
            Assert.Equal(nameLabel.FontWeight, label.FontWeight);
            Assert.Same(nameLabel.Foreground, label.Foreground);

            var box = picker.GetVisualDescendants().OfType<TextBox>().Single();
            var text = box.GetVisualDescendants().OfType<global::Avalonia.Controls.Presenters.TextPresenter>().Single();
            var view = box.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Assert.Equal(vm.StartDate!.Value.ToString("yyyy-MM-dd"), box.Text);
            var line = text.TextLayout.TextLines[0];
            Assert.True(line.Width + 20 <= view.Viewport.Width, $"the date is cut off: text {line.Width}, room {view.Viewport.Width}");
            double left = text.TranslatePoint(new Point(line.Start, 0), box)!.Value.X;
            double right = box.Bounds.Width - left - line.Width;
            Assert.True(Math.Abs(left - right) < 4, $"the date is centered: {left} free on the left, {right} on the right");

            box.Text = string.Empty; // an emptied box shows the hint, centered too
            Pump();
            var hint = box.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Watermark");
            Assert.True(hint.IsEffectivelyVisible);
            Assert.Equal(global::Avalonia.Media.TextAlignment.Center, hint.TextAlignment);
            double hintCenter = hint.TranslatePoint(new Point(hint.Bounds.Width / 2, 0), box)!.Value.X;
            Assert.True(Math.Abs(hintCenter - box.Bounds.Width / 2) < 4, $"the hint is centered: {hintCenter} in a box of {box.Bounds.Width}");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task TheChosenFilesPath_IsNotShownNextToTheImportButton()
    {
        string path = WriteFile("export.csv", ExportCsv);
        using var vm = NewViewModel(chosenFile: path);
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            string[] ids = window.GetLogicalDescendants().OfType<Control>().Select(AutomationProperties.GetAutomationId).Where(id => !string.IsNullOrEmpty(id)).ToArray()!;
            Assert.DoesNotContain("UserSeriesImport_FilePath", ids);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text is { } text && text.Contains("export.csv"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task UsingAnExtraColumnAsClose_ChangesTheViewModel_TheTable_AndFreesTheOldCloseColumn()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("export.csv", ExportCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            var adjusted = VisualById<ComboBox>(window, "UserSeriesImport_ColumnList_6");
            adjusted.SelectedItem = adjusted.ItemsSource!.Cast<UserSeriesRoleChoice>().Single(r => r.Role == UserSeriesColumnRole.Close);
            Pump();

            Assert.Equal("adj_close", vm.CloseColumn!.Label);
            Assert.Equal(UserSeriesColumnRole.None, vm.FileColumns[4].SelectedRole!.Role); // the old Close column is no longer used
            Assert.Equal(UserSeriesColumnRole.Close, vm.FileColumns[6].SelectedRole!.Role);
            Assert.Equal("(none)", ((UserSeriesRoleChoice)VisualById<ComboBox>(window, "UserSeriesImport_ColumnList_4").SelectedItem!).Label);
            Assert.Equal("3029.4", vm.TableRows[1].Cells[6].Text); // row 0 is the file's top row
            Assert.Equal("3081.0", vm.TableRows[1].Cells[4].Text); // still shown, as the file's own text
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ChoosingNoneForTheDateColumn_GeneratesDates_AndAddsAColumnOfGeneratedDates()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("good.csv", GoodCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();
            var panel = ById<StackPanel>(window, "UserSeriesImport_StartDatePanel");
            var picker = ById<CalendarDatePicker>(window, "UserSeriesImport_StartDate");
            var grid = window.GetLogicalDescendants().OfType<DataGrid>().Single();
            Assert.False(panel.IsVisible);
            Assert.Equal(6, grid.Columns.Count);

            var dateList = VisualById<ComboBox>(window, "UserSeriesImport_ColumnList_0");
            dateList.SelectedItem = dateList.ItemsSource!.Cast<UserSeriesRoleChoice>().Single(r => r.Role == UserSeriesColumnRole.None);
            Pump();

            Assert.True(vm.IsStartDateSelected);
            Assert.True(panel.IsVisible);
            Assert.Equal(vm.StartDate, picker.SelectedDate);
            Assert.Equal(7, grid.Columns.Count); // the generated dates come first
            Assert.Equal(UserSeriesFileColumn.GeneratedDateIndex, vm.FileColumns[0].Index);
            Assert.Equal(vm.StartDate!.Value.ToString("yyyy-MM-dd"), vm.TableRows[1].Cells[0].Text); // row 0 is the file's top row
            Assert.Equal("2024-01-02", vm.TableRows[1].Cells[1].Text); // the file's own date column stays visible, unused

            dateList = VisualById<ComboBox>(window, "UserSeriesImport_ColumnList_0");
            dateList.SelectedItem = dateList.ItemsSource!.Cast<UserSeriesRoleChoice>().Single(r => r.Role == UserSeriesColumnRole.Date);
            Pump();

            Assert.False(vm.IsStartDateSelected);
            Assert.Equal(6, grid.Columns.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AJsonFile_ShowsItsSixFixedValues_AndOnlyTheDateColumnHasAList()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("bars.json", JsonBars));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            var grid = window.GetLogicalDescendants().OfType<DataGrid>().Single();
            Assert.Equal(6, grid.Columns.Count);
            Assert.Single(window.GetVisualDescendants().OfType<ComboBox>().Where(c => AutomationProperties.GetAutomationId(c).StartsWith("UserSeriesImport_ColumnList_", StringComparison.Ordinal)));
            Assert.Equal("Date", ((UserSeriesRoleChoice)VisualById<ComboBox>(window, "UserSeriesImport_ColumnList_0").SelectedItem!).Label);
            Assert.Equal(2, vm.TableRows.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task PressingCheckFile_ShowsWhatItFound_UnderTheTopRow()
    {
        var service = new Mock<IUserSeriesImportService>();
        service.Setup(s => s.PreviewAsync(It.IsAny<UserSeriesImportRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserSeriesImportPlan { CanApply = true, Symbol = "USR-X", Merge = new UserSeriesMergePreview { CanApply = true } });
        using var vm = NewViewModel(service.Object, WriteFile("good.csv", GoodCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            vm.SymbolInput = "x";
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();
            var result = ById<TextBlock>(window, "UserSeriesImport_CheckResult");
            Assert.False(result.IsVisible);

            await vm.CheckFileCommand.ExecuteAsync(null);
            Pump();
            Assert.True(result.IsVisible);
            Assert.StartsWith("Check passed", result.Text);
            Assert.DoesNotContain("failed", result.Classes);

            var low = vm.LowColumn;
            vm.LowColumn = vm.CloseColumn;
            vm.CloseColumn = low;
            Pump();
            Assert.False(result.IsVisible); // the old result does not describe the new columns

            await vm.CheckFileCommand.ExecuteAsync(null);
            Pump();
            Assert.True(result.IsVisible);
            Assert.StartsWith("Check failed", result.Text);
            Assert.Contains("failed", result.Classes);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task AFileWithoutDates_ShowsTheNoteAndTheStartDate()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("nodate.csv", NoDateCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            await vm.ChooseFileCommand.ExecuteAsync(null);
            Pump();

            Assert.True(ById<StackPanel>(window, "UserSeriesImport_StartDatePanel").IsVisible);
            var warnings = ById<ItemsControl>(window, "UserSeriesImport_Warnings");
            Assert.Single(warnings.ItemsSource!.Cast<object>());
            Assert.True(warnings.GetLogicalAncestors().OfType<ScrollViewer>().First().IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task TheFooter_ShowsOnlyTheFirstProblem_OnOneLine_AndNothingWhenThereIsNone()
    {
        using var vm = NewViewModel(chosenFile: WriteFile("good.csv", GoodCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            var footer = ById<TextBlock>(window, "UserSeriesImport_FooterMessage");
            Assert.Equal(string.Empty, footer.Text);
            Assert.Equal(1, footer.MaxLines);
            Assert.Equal(global::Avalonia.Media.TextTrimming.CharacterEllipsis, footer.TextTrimming);

            await vm.ChooseFileCommand.ExecuteAsync(null);
            vm.SymbolInput = "bad name!";
            Pump();

            Assert.False(string.IsNullOrEmpty(footer.Text));
            Assert.Equal(vm.FooterMessage, footer.Text);
            Assert.True(X(window, ById<Button>(window, "UserSeriesImport_Save")) > X(window, footer));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void EscapeClosesTheWindow_AndTheScrollbarsStayVisible()
    {
        using var vm = NewViewModel();
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();

            Assert.All(window.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.GetVisualParent() is not null), s => Assert.False(s.AllowAutoHide));

            var escape = Assert.Single(window.KeyBindings, k => k.Gesture.Key == Key.Escape);
            escape.Command!.Execute(null);
            Assert.False(window.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ClosingTheViewModelsDialog_DisposesIt_AndCloseActionClosesTheWindow()
    {
        var vm = NewViewModel();
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        window.Show();
        Pump();

        Assert.NotNull(vm.CloseAction);
        vm.CancelCommand.Execute(null); // nothing runs: the dialog closes without a result
        Dispatcher.UIThread.RunJobs();

        Assert.False(window.IsVisible);
        Assert.Null(vm.Result);
    }

    [AvaloniaFact]
    public async Task WhileTheImportRuns_TheWindowCannotBeClosed()
    {
        var started = new TaskCompletionSource();
        var service = new Mock<IUserSeriesImportService>();
        service.Setup(s => s.PreviewAsync(It.IsAny<UserSeriesImportRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserSeriesImportPlan { CanApply = true, Symbol = "USR-X", Merge = new UserSeriesMergePreview { CanApply = true } });
        service.Setup(s => s.ImportAsync(It.IsAny<UserSeriesImportRequest>(), It.IsAny<CancellationToken>()))
            .Returns<UserSeriesImportRequest, CancellationToken>(async (_, token) => { started.SetResult(); await Task.Delay(Timeout.Infinite, token); return new UserSeriesImportResult(); });
        var vm = NewViewModel(service.Object, WriteFile("good.csv", GoodCsv));
        var window = new UserTimeSeriesImportWindow { DataContext = vm };
        try
        {
            window.Show();
            Pump();
            vm.SymbolInput = "x";
            await vm.ChooseFileCommand.ExecuteAsync(null);
            await vm.CheckFileCommand.ExecuteAsync(null);
            Task save = vm.ExecuteCommand.ExecuteAsync(null);
            await started.Task;

            window.Close();
            Pump();
            Assert.True(window.IsVisible);

            vm.CancelCommand.Execute(null);
            await save;
            Assert.Equal(UserTimeSeriesImportState.Loaded, vm.State);
        }
        finally { window.Close(); }
    }

    [Fact]
    public async Task TheDialogAndItsServices_ResolveFromTheApplicationContainer()
    {
        var services = new ServiceCollection();
        services.AddCommonServices(new ConfigurationBuilder().Build());
        services.AddViewModels();
        await using var provider = services.BuildServiceProvider();

        using var vm = provider.GetRequiredService<UserTimeSeriesImportViewModel>();
        using var second = provider.GetRequiredService<UserTimeSeriesImportViewModel>();

        Assert.NotSame(vm, second); // one dialog per opening
        Assert.Equal(UserTimeSeriesImportState.Idle, vm.State);
    }
}
