using System;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;

namespace StockAnalyzer.Avalonia.Views.Dialogs;

/// <summary>
/// The Import Time Series dialog (Tools menu and the left tree). Modal to the main window; the view model closes it through <c>CloseAction</c> after a stored
/// import and Escape or [Cancel] closes it without a result. While the import runs the window cannot be closed (the import has its own cancel until the daily
/// file is replaced). It holds no edit state to restore, so it opens at its default size (SA_UI_SUBWINDOW_STANDARD 1.2).
/// </summary>
public partial class UserTimeSeriesImportWindow : Window
{
    public UserTimeSeriesImportWindow()
    {
        InitializeComponent();
        SubWindowKeys.CloseOnEscape(this);
        Opened += (_, _) => WindowWorkingAreaFit.ClampHeight(this);
        Closing += OnClosing;
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
        DataContextChanged += OnDataContextChanged;
    }

    private UserTimeSeriesImportViewModel? _viewModel;
    private bool _columnsPending;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.FileColumns.CollectionChanged -= OnFileColumnsChanged;
        }

        _viewModel = DataContext as UserTimeSeriesImportViewModel;
        if (_viewModel is null) return;

        _viewModel.CloseAction = _ => Close();
        _viewModel.FileColumns.CollectionChanged += OnFileColumnsChanged;
        ScheduleColumns();
    }

    private void OnFileColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScheduleColumns();

    /// <summary>
    /// The table columns follow the columns of the file. They are rebuilt once after a burst of changes, and after the current event (a list above a column may be the sender of
    /// the change that replaces it).
    /// </summary>
    private void ScheduleColumns()
    {
        if (_columnsPending) return;
        _columnsPending = true;
        Dispatcher.UIThread.Post(BuildColumns);
    }

    private void BuildColumns()
    {
        _columnsPending = false;
        PreviewGrid.Columns.Clear();
        if (_viewModel is null) return;

        foreach (UserSeriesFileColumn file in _viewModel.FileColumns)
        {
            int position = PreviewGrid.Columns.Count;
            PreviewGrid.Columns.Add(new DataGridTemplateColumn
            {
                Width = new DataGridLength(UserTimeSeriesImportUiLayout.ColumnWidth),
                MinWidth = UserTimeSeriesImportUiLayout.ColumnMinWidth,
                Header = BuildHeader(file, _viewModel),
                CellTemplate = new FuncDataTemplate<UserSeriesTableRow>((row, _) => BuildCell(row, position)),
            });
        }
    }

    /// <summary>
    /// The heading: the list that says what the column is used for, or a fixed text for a column without a list (the generated dates, a fixed JSON value, nothing for a
    /// blank column). The file's own top row is never shown here; it is a row of the table.
    /// </summary>
    private static Control BuildHeader(UserSeriesFileColumn file, UserTimeSeriesImportViewModel vm)
    {
        var panel = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, -UserTimeSeriesImportUiLayout.HeaderSortIconReserve, 0) };
        if (!file.HasRoleList)
        {
            var name = new TextBlock { Text = file.Heading, TextTrimming = TextTrimming.CharacterEllipsis, Margin = UserTimeSeriesImportUiLayout.TableTextMargin, VerticalAlignment = VerticalAlignment.Center };
            name.Classes.Add("label");
            panel.Children.Add(name);
            AddResizeGrips(panel);
            return panel;
        }

        var list = new ComboBox
        {
            ItemsSource = file.Roles,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<UserSeriesRoleChoice>((choice, _) => new TextBlock { Text = choice?.Label }),
        };
        AutomationProperties.SetAutomationId(list, "UserSeriesImport_ColumnList_" + file.Index);
        list.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(nameof(UserSeriesFileColumn.SelectedRole)) { Source = file, Mode = BindingMode.TwoWay });
        list.Bind(IsEnabledProperty, new Binding(vm.IsJson ? nameof(UserTimeSeriesImportViewModel.CanEditDate) : nameof(UserTimeSeriesImportViewModel.CanEditColumns)) { Source = vm });
        // A press on the list must not reach the heading: the list takes the release, so the heading would think the button is still down.
        list.AddHandler(PointerPressedEvent, static (_, e) => e.Handled = true);
        panel.Children.Add(list);
        AddResizeGrips(panel);
        return panel;
    }

    /// <summary>
    /// The two ends of a heading are where its column border is dragged. The list covers the whole heading, so an invisible strip lies over each end: a press there
    /// goes to the heading, from the press to the release.
    /// </summary>
    private static void AddResizeGrips(Panel panel)
    {
        foreach (HorizontalAlignment side in new[] { HorizontalAlignment.Left, HorizontalAlignment.Right })
        {
            panel.Children.Add(new Border { Width = UserTimeSeriesImportUiLayout.ColumnResizeGripWidth, HorizontalAlignment = side, Background = Brushes.Transparent });
        }
    }

    private static Control BuildCell(UserSeriesTableRow? row, int position)
    {
        var cell = new TextBlock
        {
            Text = row is not null && position < row.Cells.Count ? row.Cells[position].Text : string.Empty,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Right,
            Margin = UserTimeSeriesImportUiLayout.TableTextMargin,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        cell.Classes.Set("columnName", row?.IsNameRow == true);
        cell.Classes.Set("invalid", row is not null && position < row.Cells.Count && !row.Cells[position].IsValid);
        return cell;
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (DataContext is UserTimeSeriesImportViewModel { State: UserTimeSeriesImportState.Saving })
        {
            e.Cancel = true;
        }
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e) => BeginMoveDrag(e);
}
