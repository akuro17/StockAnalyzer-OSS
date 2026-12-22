using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Notes;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Avalonia.Views.Notes;

public partial class NoteTimelineView : UserControl
{
    /// <summary>Infinite scroll (sa_implement, Notes main timeline infinite scroll Task 5)
    /// fires <see cref="NoteTimelineViewModel.LoadMoreVisibleNotesAsync"/> once the unfilled space
    /// below the last currently-loaded card drops to this many pixels, so the next page is already
    /// appended just before the user would otherwise reach the bottom - rather than only after they
    /// hit it and see an empty gap.</summary>
    private const double LoadMoreScrollThreshold = 300.0;

    private NoteTimelineViewModel? _viewModel;
    private Vector _savedListScrollOffset;
    private bool _scrollRestorePending;

    // A visible, localized phrase sets the minimum readable horizontal span; this is not a fixed pixel breakpoint.
    private const int BodyWidthSampleLength = 20;

    private readonly Grid _paneGrid;
    private readonly Control[] _panes;
    private readonly GridSplitter[] _paneSplitters;
    private readonly ToggleButton[] _paneButtons;
    private readonly Control _paneSwitcher;
    private readonly ScrollViewer _searchPane;
    private readonly Button _newNoteButton;
    private readonly Button[] _composeActions;
    private readonly Button[] _pageActions;
    private TopLevel? _metricsHost;
    private bool _paneCheckQueued;
    private double _renderedBodyChrome;
    private GridLength _wideActionsWidth;
    private GridLength _wideSearchWidth;
    private bool _isNarrow;
    private int _narrowPane = BodyPane;

    private const int ActionsPane = 0;
    private const int BodyPane = 1;
    private const int SearchPane = 2;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.WidthChanged && IsLoaded)
            UpdatePaneLayout(e.NewSize.Width);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LocalizationManager.Instance.LocaleChanged += OnPaneMetricChanged;
        if (_viewModel is not null)
        {
            // Initial DataContext may already be present; remove/add also restores it after a tab move.
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.DisplayedNotes.CollectionChanged -= OnPaneMetricChanged;
            _viewModel.DisplayedNotes.CollectionChanged += OnPaneMetricChanged;
        }
        _metricsHost = TopLevel.GetTopLevel(this);
        if (_metricsHost is not null) _metricsHost.ScalingChanged += OnPaneMetricChanged;
        LayoutUpdated += OnPaneLayoutUpdated;
        QueuePaneCheck();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty ||
            change.Property == FontStyleProperty || change.Property == FontWeightProperty ||
            change.Property == FontStretchProperty)
            QueuePaneCheck();
    }

    private void OnPaneMetricChanged(object? sender, EventArgs e) => QueuePaneCheck();

    private void OnPaneLayoutUpdated(object? sender, EventArgs e)
    {
        if (!IsLoaded || !_panes[BodyPane].IsEffectivelyVisible) return;
        var timeline = this.FindControl<ScrollViewer>("TimelineScrollViewer")!;
        if (!timeline.IsEffectivelyVisible) return;
        var card = timeline.GetVisualDescendants().OfType<NoteCardView>().FirstOrDefault();
        if (card?.FindControl<SelectableTextBlock>("BodyTextBlock") is not { Bounds.Width: > 0 } text) return;
        var columns = _paneGrid.ColumnDefinitions;

        // Read the rendered width ultimately available to the text. This also includes template
        // and host chrome. Add the wide splitters when the observation was made with them hidden.
        double measured = Bounds.Width - columns[0].ActualWidth - columns[4].ActualWidth - text.Bounds.Width;
        if (_isNarrow) measured += _paneSplitters[0].Width + _paneSplitters[1].Width;
        if (measured <= _renderedBodyChrome) return;
        _renderedBodyChrome = measured;
        QueuePaneCheck();
    }

    private void QueuePaneCheck()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(QueuePaneCheck);
            return;
        }
        if (_paneCheckQueued || _metricsHost is null) return;
        _paneCheckQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _paneCheckQueued = false;
            if (IsLoaded && _metricsHost is not null) UpdatePaneLayout(Bounds.Width);
        }, DispatcherPriority.Loaded);
    }

    private double BodyPaneWidth(double splitterWidth)
    {
        var timeline = this.FindControl<ScrollViewer>("TimelineScrollViewer")!;
        var card = timeline.GetVisualDescendants().OfType<NoteCardView>().FirstOrDefault();
        var text = card?.FindControl<SelectableTextBlock>("BodyTextBlock");
        var firstNote = _viewModel?.DisplayedNotes.FirstOrDefault();
        string sample = LocalizationManager.Instance["Note_ComposeBody_Watermark"];
        sample = sample[..Math.Min(sample.Length, BodyWidthSampleLength)];
        double fontSize = firstNote?.BodyFontSize ?? NotesSettingsConstants.DefaultBodyFontSize;
        var typeface = new Typeface(text?.FontFamily ?? FontFamily, text?.FontStyle ?? FontStyle,
            text?.FontWeight ?? FontWeight, text?.FontStretch ?? FontStretch);
        var sampleText = new FormattedText(sample, CultureInfo.CurrentUICulture, FlowDirection, typeface, fontSize, Brushes.Black);

        // Prefer rendered card chrome. While the old center is too narrow to lay out text, read
        // the same fixed thread gutter and insets from the actual view, not duplicated constants.
        double cardChrome = 0;
        if (card?.Content is Grid content && card.FindControl<Border>("PremiumCardBorder") is { } frame)
        {
            double structural = content.ColumnDefinitions.Take(content.ColumnDefinitions.Count - 1)
                .Sum(c => c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth)
                + Horizontal(content.Margin) + Horizontal(frame.Margin)
                + Horizontal(frame.Padding) + Horizontal(frame.BorderThickness);
            cardChrome = Math.Max(structural, text is { Bounds.Width: > 0 }
                ? card.Bounds.Width - text.Bounds.Width : 0);
        }

        double scrollChrome = timeline.Viewport.Width > 0 ? Math.Max(0, timeline.Bounds.Width - timeline.Viewport.Width) : 0;
        var scrollBar = timeline.GetVisualDescendants().OfType<ScrollBar>().FirstOrDefault(s =>
            ReferenceEquals(s.TemplatedParent, timeline) && s.Orientation == Orientation.Vertical);
        if (scrollBar is not null)
        {
            double styledWidth = double.IsNaN(scrollBar.Width) ? scrollBar.MinWidth : scrollBar.Width;
            scrollChrome = Math.Max(scrollChrome, Math.Max(styledWidth, scrollBar.Bounds.Width)
                + Horizontal(scrollBar.Margin) + Horizontal(timeline.Padding));
        }
        double layoutChrome = cardChrome + scrollChrome + Horizontal(_panes[BodyPane].Margin) + splitterWidth;
        return sampleText.Width + Math.Max(layoutChrome, _renderedBodyChrome);
    }

    private static double Horizontal(Thickness thickness) => thickness.Left + thickness.Right;

    private static double ButtonRowWidth(Button[] buttons)
    {
        // These are equal-width Grid cells. The widest localized label with its own insets
        // sets the minimum cell width. Use the containing card's actual chrome once.
        double cellWidth = 0;
        foreach (var button in buttons)
        {
            string text = button.Content as string ?? string.Empty;
            if (text.StartsWith('[') && text.EndsWith(']')) text = string.Empty; // Not a loaded locale label.
            var typeface = new Typeface(button.FontFamily, button.FontStyle, button.FontWeight, button.FontStretch);
            var width = new FormattedText(text, CultureInfo.CurrentUICulture, button.FlowDirection, typeface, button.FontSize, Brushes.Black).Width;
            cellWidth = Math.Max(cellWidth, Math.Max(button.MinWidth, width + Horizontal(button.Padding) + Horizontal(button.BorderThickness))
                + Horizontal(button.Margin));
        }
        var frame = buttons[0].GetVisualAncestors().OfType<Border>().FirstOrDefault();
        return buttons.Length * cellWidth + (frame is null ? 0
            : Horizontal(frame.Margin) + Horizontal(frame.Padding) + Horizontal(frame.BorderThickness));
    }

    private void UpdatePaneLayout(double availableWidth)
    {
        var columns = _paneGrid.ColumnDefinitions;
        if (!_isNarrow)
        {
            _wideActionsWidth = columns[0].Width;
            _wideSearchWidth = columns[4].Width;
        }

        double minActions = Math.Max(ButtonRowWidth([_newNoteButton]), ButtonRowWidth(_composeActions))
            + Horizontal(_panes[ActionsPane].Margin);
        double minSearch = ButtonRowWidth(_pageActions) + Horizontal(_searchPane.Margin);
        double paneWidth = Math.Max(_wideActionsWidth.Value, minActions) + Math.Max(_wideSearchWidth.Value, minSearch);
        double splitterWidth = _paneSplitters[0].Width + _paneSplitters[1].Width;
        bool narrow = availableWidth < Math.Ceiling(paneWidth + BodyPaneWidth(splitterWidth));
        columns[0].MinWidth = narrow ? 0 : minActions;
        columns[4].MinWidth = narrow ? 0 : minSearch;
        if (_isNarrow == narrow) return;

        var focus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        int focusedPane = focus is null ? -1
            : Array.FindIndex(_panes, pane => ReferenceEquals(focus, pane) || pane.IsVisualAncestorOf(focus));
        bool selectorFocused = focus is not null && _paneSwitcher.IsVisualAncestorOf(focus);
        bool splitterFocused = focus is GridSplitter splitterFocus && Array.IndexOf(_paneSplitters, splitterFocus) >= 0;
        _isNarrow = narrow;
        if (narrow && focusedPane >= 0)
            _narrowPane = focusedPane;

        columns[0].Width = narrow ? new GridLength(0) : _wideActionsWidth;
        columns[4].Width = narrow ? new GridLength(0) : _wideSearchWidth;
        foreach (var splitter in _paneSplitters)
            splitter.IsVisible = !narrow;
        for (int i = 0; i < _panes.Length; i++)
            Grid.SetColumn(_panes[i], narrow ? 2 : i * 2);
        _paneSwitcher.IsVisible = narrow;
        _searchPane.VerticalScrollBarVisibility = narrow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        UpdateVisiblePane();

        if (narrow && splitterFocused)
            _paneButtons[_narrowPane].Focus(NavigationMethod.Tab);

        if (!narrow && selectorFocused)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_isNarrow) return;
                var current = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
                if (current is { IsEffectivelyVisible: true } && !ReferenceEquals(current, focus)) return;
                _panes[_narrowPane].GetVisualDescendants().OfType<Control>()
                    .FirstOrDefault(c => c is { IsTabStop: true, Focusable: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true })
                    ?.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }
    }

    private void SelectNarrowPane(object? sender, RoutedEventArgs e)
    {
        if (!_isNarrow || sender is not ToggleButton selected) return;
        int pane = Array.IndexOf(_paneButtons, selected);
        if (pane < 0) return;
        _narrowPane = pane;
        UpdateVisiblePane();
    }

    private void UpdateVisiblePane()
    {
        for (int i = 0; i < _panes.Length; i++)
        {
            _panes[i].IsVisible = !_isNarrow || i == _narrowPane;
            _paneButtons[i].IsChecked = i == _narrowPane;
        }
    }

    public NoteTimelineView()
    {
        InitializeComponent();

        _paneGrid = this.FindControl<Grid>("NotesPaneGrid")!;
        _searchPane = this.FindControl<ScrollViewer>("NotesSearchPane")!;
        _paneSwitcher = this.FindControl<Control>("PaneSwitcher")!;
        _panes = [this.FindControl<Grid>("NotesActionsPane")!, this.FindControl<Panel>("NotesBodyPane")!, _searchPane];
        _paneSplitters = [this.FindControl<GridSplitter>("LeftNotesSplitter")!, this.FindControl<GridSplitter>("RightNotesSplitter")!];
        _paneButtons = [this.FindControl<ToggleButton>("ActionsPaneButton")!, this.FindControl<ToggleButton>("BodyPaneButton")!,
            this.FindControl<ToggleButton>("SearchPaneButton")!];
        _newNoteButton = this.FindControl<Button>("NewTimelineNoteButton")!;
        _composeActions = [this.FindControl<Button>("SaveTimelineNoteButton")!, this.FindControl<Button>("CancelTimelineNoteButton")!,
            this.FindControl<Button>("AttachTimelineNoteButton")!];
        _pageActions = [this.FindControl<Button>("PreviousCatalystsPageButton")!, this.FindControl<Button>("NextCatalystsPageButton")!];
        Loaded += (_, _) => UpdatePaneLayout(Bounds.Width);

        // AutoCompleteBox.ItemFilter/ItemSelector are delegate-typed CLR properties, not simple
        // Avalonia styled properties - there is no XAML markup for them, so the unified search box's
        // custom Kind-agnostic filter/select-text behavior (sa_implement Task 3) is wired here.
        if (this.FindControl<AutoCompleteBox>("SearchSuggestionBox") is { } searchBox)
        {
            searchBox.ItemFilter = FilterSearchSuggestion;
            searchBox.ItemSelector = SelectSearchSuggestionText;
            searchBox.TextChanged += SearchSuggestionBox_TextChanged;
        }

        // Infinite scroll (Task 5): TimelineScrollViewer is also used by OnViewModelPropertyChanged
        // below for the unrelated "preserve scroll position across a detail-page visit" feature; both
        // subscriptions are independent and never interfere with each other. No matching
        // detach/unsubscribe is needed here (unlike _viewModel.PropertyChanged below) - the
        // ScrollViewer is a child control owned by this View, not a DI Singleton, so both are
        // garbage-collected together when a torn-off tab discards this View instance.
        if (this.FindControl<ScrollViewer>("TimelineScrollViewer") is { } timelineScrollViewer)
        {
            timelineScrollViewer.ScrollChanged += TimelineScrollViewer_ScrollChanged;
        }

        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.DisplayedNotes.CollectionChanged -= OnPaneMetricChanged;
        }

        _viewModel = DataContext as NoteTimelineViewModel;

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.DisplayedNotes.CollectionChanged += OnPaneMetricChanged;
        }
        QueuePaneCheck();
    }

    /// <summary>
    /// NoteTimelineViewModel is registered Transient (ServiceCollectionExtensions.cs) per tab
    /// instance. When ITearOffService.TearOff moves this tab into a DetachedWindow or discards
    /// the View, unsubscribing from PropertyChanged prevents the old View from remaining
    /// referenced by the ViewModel's event list and leaking - same pattern TagCellControl/HeatmapTileControl/ViewSwitcher already
    /// guard against for their own long-lived subscriptions.
    /// </summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= OnPaneLayoutUpdated;
        LocalizationManager.Instance.LocaleChanged -= OnPaneMetricChanged;
        if (_metricsHost is not null) _metricsHost.ScalingChanged -= OnPaneMetricChanged;
        _metricsHost = null;
        base.OnDetachedFromVisualTree(e);

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.DisplayedNotes.CollectionChanged -= OnPaneMetricChanged;
        }
    }

    /// <summary>
    /// Preserves the timeline list's scroll position across a visit to an individual Note's detail
    /// page (Feature A, sa_implementation_plan.md Task A3). NoteTimelineViewModel only tracks
    /// whether a detail page is open (SelectedDetailItem, a plain nullable reference) - it cannot
    /// hold Avalonia types such as Vector/ScrollViewer itself (Primitive Barrier,
    /// SA_ARCHITECTURE_RULES.md), so the actual ScrollViewer.Offset capture/restore is this View's
    /// own concern, done by watching that one property from here instead.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NoteTimelineViewModel.SelectedDetailItem))
        {
            return;
        }

        if (this.FindControl<ScrollViewer>("TimelineScrollViewer") is not { } scrollViewer)
        {
            return;
        }

        if (_viewModel?.SelectedDetailItem is not null)
        {
            // Detail page just opened: remember where the list was scrolled to - unless a restore
            // from a previous "Back" click is still in flight (sa_constraint_report.md Low [Nit]).
            // In that window scrollViewer.Offset does not yet reflect the real list position (the
            // restore below is deliberately deferred a dispatcher tick past the ScrollViewer
            // becoming visible again), so capturing it now would overwrite the correct saved value
            // with a stale, not-yet-restored one. The already-saved value is still the right one to
            // keep, since the user has not visually seen the list settle since that earlier "Back".
            if (!_scrollRestorePending)
            {
                _savedListScrollOffset = scrollViewer.Offset;
            }

            // Opening a Catalyst must show its detail even if the search pane currently owns the narrow viewport.
            if (_isNarrow && _narrowPane != BodyPane)
            {
                _narrowPane = BodyPane;
                UpdateVisiblePane();
                _paneButtons[BodyPane].Focus(NavigationMethod.Tab);
            }
        }
        else
        {
            // Back to list: the ScrollViewer's IsVisible binding flips to true in this same
            // notification, but its Extent/Viewport only reflect that after the next layout pass -
            // setting Offset synchronously here would clamp against the still-stale (hidden) size.
            // Posting defers the restore until after that pass; _scrollRestorePending marks the
            // window during which a re-opened detail page must not treat Offset as trustworthy.
            _scrollRestorePending = true;
            var savedOffset = _savedListScrollOffset;
            Dispatcher.UIThread.Post(() =>
            {
                scrollViewer.Offset = savedOffset;
                _scrollRestorePending = false;
            });
        }
    }

    /// <summary>Infinite scroll (sa_implement Task 5): once the space below the last loaded card
    /// shrinks to <see cref="LoadMoreScrollThreshold"/> pixels, requests the next page from the
    /// ViewModel. Guarded by <see cref="NoteTimelineViewModel.HasMoreVisibleNotes"/>/
    /// <see cref="NoteTimelineViewModel.IsLoadingMoreNotes"/> here purely to skip the distance
    /// calculation on every irrelevant scroll event once there's nothing left to load or a load is
    /// already in flight - LoadMoreVisibleNotesAsync itself re-checks both and is safe to call
    /// unconditionally. Also skipped while the detail page is open (SelectedDetailItem non-null):
    /// TimelineScrollViewer's IsVisible binding hides it then, but a stale ScrollChanged from just
    /// before that binding takes effect must not trigger a load for a list the user cannot see.</summary>
    private void TimelineScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_viewModel is not { SelectedDetailItem: null, HasMoreVisibleNotes: true, IsLoadingMoreNotes: false } viewModel)
        {
            return;
        }

        if (sender is not ScrollViewer { IsEffectivelyVisible: true } scrollViewer)
        {
            return;
        }

        var distanceToBottom = scrollViewer.Extent.Height - scrollViewer.Viewport.Height - scrollViewer.Offset.Y;
        if (distanceToBottom <= LoadMoreScrollThreshold)
        {
            _ = viewModel.LoadMoreVisibleNotesAsync();
        }
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>Matches the unified suggestion box's items by DisplayName regardless of Kind
    /// (Ticker/Watchlist/Portfolio/Filter/Tag all filter the same way), case-insensitive prefix match
    /// (fix request #2, 7th round) - the same behavior FilterMode="StartsWith" gives every other
    /// AutoCompleteBox in the app (MainWindow's Symbol box, the compose panel's Related-ticker box).
    /// A substring/Contains match was used here initially, but that let unrelated mid-string
    /// characters pull in noisy suggestions inconsistent with the rest of the app's search boxes.</summary>
    private static bool FilterSearchSuggestion(string? search, object? item) =>
        item is NoteScopeSuggestion suggestion &&
        (string.IsNullOrEmpty(search) || suggestion.DisplayName.StartsWith(search, StringComparison.OrdinalIgnoreCase));

    private static string SelectSearchSuggestionText(string? search, object? item) =>
        item is NoteScopeSuggestion suggestion ? suggestion.DisplayName : search ?? string.Empty;

    /// <summary>Fired whenever the unified search box's text changes, including when the user
    /// manually deletes it back to empty or types a free-text search term. Handles both suggestion
    /// clearing and live full-text search.</summary>
    private void SearchSuggestionBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is not AutoCompleteBox box || DataContext is not NoteTimelineViewModel vm)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(box.Text))
        {
            vm.ClearActiveSuggestionFilter();
            vm.SearchText = string.Empty;
            return;
        }

        // If the box's text matches the active suggestion's display text (e.g. "Semiconductor", "#earnings"),
        // leave SearchText empty so we filter by that dimension without restricting note body text.
        if (string.Equals(box.Text, vm.SearchBoxDisplayText, StringComparison.Ordinal))
        {
            vm.SearchText = string.Empty;
        }
        else
        {
            // Free-text typed by user: update SearchText for live search
            vm.SearchText = box.Text.Trim();
        }
    }

    /// <summary>Enter key pressed in the unified search box: confirms suggestion if selected,
    /// or resolves typed text into hashtag, known suggestion, ticker chip, or full-text search.</summary>
    private void SearchSuggestionBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not AutoCompleteBox box || DataContext is not NoteTimelineViewModel vm) return;
        if (e.Key == Key.Enter)
        {
            var text = box.Text?.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                if (text.StartsWith('#') && text.Length > 1)
                {
                    vm.SelectSuggestion(NoteScopeSuggestion.ForHashtag(text[1..]));
                    vm.SearchText = string.Empty;
                }
                else if (vm.AvailableSearchSuggestions.FirstOrDefault(s => string.Equals(s.DisplayName, text, StringComparison.OrdinalIgnoreCase)) is { } match)
                {
                    vm.SelectSuggestion(match);
                    vm.SearchText = string.Empty;
                }
                else if (vm.AvailableTickers.Contains(text, StringComparer.OrdinalIgnoreCase) ||
                         vm.AvailableTickers.Contains(text + ".T", StringComparer.OrdinalIgnoreCase))
                {
                    SymbolAutoCompleteInputHelper.ApplyTypedSymbol(text, symbol => vm.SelectSuggestion(NoteScopeSuggestion.ForTicker(symbol)));
                    vm.SearchText = string.Empty;
                }
                else
                {
                    // Free-text search: run immediately on Enter instead of waiting for debounce.
                    vm.SearchText = text;
                    _ = vm.TriggerImmediateSearchAsync();
                }
            }
            else
            {
                _ = vm.TriggerImmediateSearchAsync();
            }
            box.IsDropDownOpen = false;
        }
    }

    /// <summary>Fires when a suggestion is picked from the dropdown (mouse click or keyboard
    /// confirm) - dispatches the Kind-specific apply/clear logic (sa_implement Task 2).</summary>
    private void SearchSuggestionBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is AutoCompleteBox { SelectedItem: NoteScopeSuggestion suggestion } && DataContext is NoteTimelineViewModel vm)
        {
            vm.SelectSuggestion(suggestion);
            vm.SearchText = string.Empty;
        }
    }

    /// <summary>
    /// Enter key pressed in the compose panel's Related-ticker AutoCompleteBox (fix request #3).
    /// Uses the box's own DataContext (NoteEditorViewModel, via the panel's
    /// DataContext="{Binding EditingNote}" override) rather than this.DataContext, which is the
    /// UserControl's NoteTimelineViewModel.
    /// </summary>
    private void RelatedTickerBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not AutoCompleteBox box) return;
        if (e.Key == Key.Enter)
        {
            if (box.DataContext is NoteEditorViewModel vm)
            {
                SymbolAutoCompleteInputHelper.ApplyTypedSymbol(box.Text, symbol => vm.RelatedTicker = symbol);
            }
            box.IsDropDownOpen = false;
        }
    }

    private void RelatedTickerBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is AutoCompleteBox box && box.SelectedItem is string selectedSymbol && box.DataContext is NoteEditorViewModel vm)
        {
            SymbolAutoCompleteInputHelper.ApplySelectedSymbol(selectedSymbol, vm.RelatedTicker, symbol => vm.RelatedTicker = symbol);
        }
    }

    /// <summary>
    /// "Attach Image" button in the compose panel (fix request #3, 2nd round): opens the OS file
    /// picker, reads each selected file's bytes, and stages them via
    /// NoteEditorViewModel.AddPendingAttachment - the same staging step SaveAsync already turns
    /// into real Attachment rows, so this is purely the missing UI entry point rather than new
    /// backend behavior. Also captures the TextBox's current CaretIndex and calls
    /// InsertImagePlaceholder first (Task E, Note Tab Enhancements), so Image Display Mode = Inline
    /// can later render the image at the exact position it was attached at, not just in the bottom
    /// thumbnail row.
    /// sa_minimal_fix (SAで制約確認 remediation, Finding 4): the file picker allows selecting
    /// multiple images at once (AllowMultiple=true). A prior version re-read
    /// ComposeBodyTextBox.CaretIndex from the live control on every loop iteration, assuming it would
    /// advance to track each prior iteration's InsertImagePlaceholder call (a programmatic Body
    /// mutation from the ViewModel side) - a headless-UI repro test proved Avalonia's bound TextBox
    /// does NOT advance CaretIndex for such a change (it stays at its pre-mutation value), so every
    /// image beyond the first landed at the same stale position, inserting BEFORE the previous one and
    /// reversing the selected order. Fixed by reading CaretIndex once, then tracking a local running
    /// offset advanced by each inserted token's own length - independent of any TextBox rebinding
    /// timing.
    /// </summary>
    private async void AttachImageButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not NoteEditorViewModel vm) return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        // async void: an exception leaving this handler would be raised on the UI synchronization context and end the process,
        // so everything after the guard returns is inside try/catch (AsyncVoidHandlerGuardTests enforces this). The stream is read
        // before the ViewModel is touched, so a failed file never leaves a placeholder without its attachment.
        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = LocalizationManager.Instance.Get("Note_FilePicker_AttachImage_Title"),
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(LocalizationManager.Instance.Get("Note_FilePicker_Images_TypeName")) { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.webp" } }
                }
            });

            var composeBodyTextBox = this.FindControl<TextBox>("ComposeBodyTextBox");
            var insertionIndex = composeBodyTextBox?.CaretIndex ?? vm.Body.Length;
            foreach (var file in files)
            {
                await using var stream = await file.OpenReadAsync();
                using var memoryStream = new MemoryStream();
                await stream.CopyToAsync(memoryStream);

                var localId = Guid.NewGuid();
                vm.InsertImagePlaceholder(insertionIndex, localId);
                vm.AddPendingAttachment(memoryStream.ToArray(), file.Name, localId);
                insertionIndex += NoteImageTokenExtractor.Build(localId).Length;
            }
        }
        catch (OperationCanceledException)
        {
            // The user cancelled the picker.
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "{Handler} failed", nameof(AttachImageButton_Click));
        }
    }
}

