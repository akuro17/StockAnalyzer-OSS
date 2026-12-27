using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Converters;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Configuration;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Configuration;
using StockAnalyzer.Core.Services.Backtest.Engine;

namespace StockAnalyzer.Avalonia.ViewModels.Backtest;

/// <summary>Display preview section for a saved backtest condition template.</summary>
public sealed record BacktestTemplatePreviewSection(
    string SectionTitle,
    IReadOnlyList<string> ConditionDescriptions,
    bool HasItems);

/// <summary>Left-column nav display item (spec-external UX request: mirror the reference
/// Screener/Indicator "All Filters"/"Indicators" hierarchical nav list exactly, instead of a flat
/// group-name list). Backtest only ever has one category section ("Indicators" - "Columns"/"Criteria"
/// are Screener-only concepts, already excluded per <see cref="BacktestIndicatorSelectionViewModel"/>'s
/// own class remarks), so this is a minimal local type rather than reusing Screener's own
/// <c>ScreenerGroupDisplayItem</c> (which models Columns/Criteria sections this tab does not have).</summary>
public sealed class BacktestIndicatorGroupDisplayItem
{
    public bool IsHeader { get; init; }
    public bool IsAllFilters { get; init; }
    public bool IsSeparator { get; init; }
    public bool IsTemplates { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public bool IsSelectable => !IsHeader && !IsSeparator;
    public bool IsStandardItem => !IsHeader && !IsAllFilters && !IsSeparator && !IsTemplates;
}

/// <summary>Task 6 condition-builder Timeframe picker item: wraps <see cref="BacktestConditionSide.Frame"/>'s
/// nullable convention ("Same as run") as a display-friendly, pre-localized option, since
/// <c>EnumToLocalizedDisplayNameConverter</c> has no representation for a null enum value.</summary>
public sealed class BacktestConditionFrameOption
{
    public TimeFrame? Value { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public override string ToString() => DisplayName;
}

/// <summary>
/// One row of BacktestWindow Tab 2's "added indicators" list (spec §9.6).
/// </summary>
public partial class BacktestIndicatorSelectionItem : ObservableObject
{
    public string Key { get; }
    public IndicatorType Type { get; }
    public string DisplayName { get; }

    [ObservableProperty]
    private TimeFrame? _frame;

    [ObservableProperty]
    private CoreIndicatorParameterBase? _parameters;

    public BacktestIndicatorSelectionItem(string key, IndicatorType type, string displayName, TimeFrame? frame, CoreIndicatorParameterBase? parameters)
    {
        Key = key;
        Type = type;
        DisplayName = displayName;
        _frame = frame;
        _parameters = parameters;
    }
}

/// <summary>
/// BacktestWindow Tab 2 (spec §5.3/§9.6): a dedicated 3-column indicator picker built on the same
/// <see cref="IScreenerCatalogProvider"/> the Screener's <c>IndicatorRegistrationViewModel</c> uses,
/// but restricted to <see cref="ScreenerItemCategoryType.Indicator"/> catalog entries only (Columns
/// and Criteria are screener-only concepts, explicitly excluded per spec §5.3/§9.6) — and never
/// modifies <c>IndicatorRegistrationViewModel</c>/<c>ScreenerViewModel</c> themselves (spec §3.2).
/// "Unsupported" (spec §5.3: unsupported indicators are rejected as UnsupportedIndicator) is determined objectively via
/// <see cref="IIndicatorFactory.IsRegistered"/> - an indicator type the factory cannot construct at
/// all obviously cannot be computed for a backtest run either. Selecting one shows a warning instead
/// of silently discarding it; it is never added to <see cref="AddedIndicators"/>.
/// </summary>
public partial class BacktestIndicatorSelectionViewModel : ViewModelBase
{
    private readonly IScreenerCatalogProvider _catalogProvider;
    private readonly IIndicatorFactory? _indicatorFactory;

    /// <summary>Lower bound of the condition Offset input boxes: the causality invariant (never below the current bar). Decimal because the input control's bounds are decimals.</summary>
    public decimal MinConditionOffset => BacktestConditionOffsetRule.MinOffset;

    /// <summary>Upper bound of the condition Offset input boxes: the configured <c>Backtest:MaxConditionOffset</c>, the same value the saved-configuration validation enforces.</summary>
    public decimal MaxConditionOffset { get; }
    private readonly ILocalizationService _localizationService;
    private readonly IDialogService? _dialogService;

    /// <summary>Opens the Add/Edit Group dialog for the tree editor; without a dialog service (headless use) nothing is edited.</summary>
    private async System.Threading.Tasks.Task<ConditionGroupEditResult?> EditConditionGroupAsync(ConditionGroupEditRequest request)
        => _dialogService is null
            ? null
            : await _dialogService.ShowConditionGroupEditDialogAsync(new StockAnalyzer.Avalonia.ViewModels.Dialogs.ConditionGroupEditDialogViewModel(request));
    private System.Collections.Generic.List<ScreenerCatalogItem> _allIndicatorItems = new();
    private int _nextKeySuffix = 1;

    /// <summary>
    /// Round 2 (docs/sa_improvement_plan_BacktestUiCleanupRound2 Task 3): drives the same
    /// toast-notification overlay <see cref="Views.IndicatorSettingsWindow"/>'s "Library -> Active" flow
    /// already uses (<see cref="ViewModels.Dialogs.IndicatorSettingsDialogViewModel.AddSelectedLibraryIndicator"/>),
    /// so adding a condition here confirms itself the exact same way - the user's explicit "no inventing a
    /// different notification style" instruction. <see cref="BacktestWindow"/>'s own toast overlay Border
    /// binds directly to this property, mirroring <c>IndicatorSettingsWindow.axaml</c>'s own binding shape.
    /// </summary>
    public IToastNotificationService ToastService { get; }

    public ObservableCollection<BacktestIndicatorGroupDisplayItem> NavGroups { get; } = new();
    public ObservableCollection<ScreenerCatalogItem> FilteredItems { get; } = new();
    public ObservableCollection<BacktestIndicatorSelectionItem> AddedIndicators { get; } = new();

    /// <summary>
    /// The condition editor state: six fixed roots (Entry/Exit/Reverse x Long/Short) of AND/OR groups and comparisons. The editor works on this tree only;
    /// the run, save and load paths convert it with <see cref="BacktestConditionTreeViewModel.Build"/> / <see cref="BacktestConditionTreeViewModel.Load"/>.
    /// A run whose tree has no comparison behaves like a run without conditions (falls back to <see cref="Services.Backtest.Engine.NoOpBacktestStrategy"/>).
    /// </summary>
    public BacktestConditionTreeViewModel ConditionTree { get; }

    private readonly TemplateCrudHelper<BacktestConditionTemplate>? _templateCrud;

    /// <summary>Stored signal condition templates.</summary>
    public ObservableCollection<BacktestConditionTemplate> ConditionTemplates { get; } = new();

    /// <summary>Display sections previewing the contents of the currently selected template.</summary>
    public ObservableCollection<BacktestTemplatePreviewSection> SelectedTemplateConditionPreviewSections { get; } = new();

    /// <summary>Name entered in the top editor to save the current condition tree as a new template.</summary>
    [ObservableProperty]
    private string _newTemplateName = string.Empty;

    /// <summary>The template currently selected in the center column template list.</summary>
    [ObservableProperty]
    private BacktestConditionTemplate? _selectedConditionTemplate;

    /// <summary>True when the left column selection is the "Templates" navigation item.</summary>
    public bool IsTemplatesCategory => SelectedGroupItem?.IsTemplates == true;

    /// <summary>True when the left column selection is not the "Templates" item (i.e. standard catalog mode).</summary>
    public bool IsNotTemplatesCategory => !IsTemplatesCategory;

    /// <summary>True when no template is selected or the selected template has no conditions.</summary>
    public bool IsSelectedTemplateEmpty => SelectedConditionTemplate == null || SelectedTemplateConditionPreviewSections.Count == 0;

    /// <summary>"Leaves n / Groups n / Largest section n of m nodes" for the editor's footer line.</summary>
    [ObservableProperty]
    private string _conditionTreeSummaryText = string.Empty;

    /// <summary>The inline warning shown while a section exceeds the depth or node limit (for example a migrated legacy configuration); informational only, it disables nothing. Null when within the limits.</summary>
    [ObservableProperty]
    private string? _conditionTreeLimitWarning;

    private void RefreshConditionTreeTexts()
    {
        BacktestConditionTree tree = ConditionTree.Build();
        int leaves = 0;
        int nonRootGroups = 0;
        int largestSection = 0;
        var warnings = new List<string>();
        foreach ((BacktestConditionSection section, TradeSide side) in BacktestConditionTree.CanonicalRoots)
        {
            BacktestConditionGroup root = tree.Root(section, side);
            BacktestConditionTreeSize size = BacktestConditionTreeRule.Measure(root);
            int rootLeaves = CountLeaves(root);
            leaves += rootLeaves;
            nonRootGroups += size.NodeCount - rootLeaves - 1;
            largestSection = Math.Max(largestSection, size.NodeCount);

            string rootName = BacktestConditionTree.RootName(section, side);
            if (size.Depth > ConditionTree.MaxDepth)
            {
                warnings.Add(_localizationService.GetFormattedString(
                    "Backtest_ConditionTree_DepthWarning",
                    "{0}: depth {1} exceeds the limit {2}; simplify before saving.",
                    rootName, size.Depth, ConditionTree.MaxDepth));
            }
            if (size.NodeCount > ConditionTree.MaxNodes)
            {
                warnings.Add(_localizationService.GetFormattedString(
                    "Backtest_ConditionTree_NodeWarning",
                    "{0}: {1} nodes exceed the limit {2}; simplify before saving.",
                    rootName, size.NodeCount, ConditionTree.MaxNodes));
            }
        }

        ConditionTreeSummaryText = _localizationService.GetFormattedString(
            "Backtest_ConditionTree_Counts",
            "Leaves {0} / Groups {1} / Largest section {2} of {3} nodes",
            leaves, nonRootGroups, largestSection, ConditionTree.MaxNodes);
        ConditionTreeLimitWarning = warnings.Count == 0 ? null : string.Join(" ", warnings);
    }

    private static int CountLeaves(BacktestConditionGroup group)
    {
        int leaves = 0;
        foreach (IBacktestConditionNode child in group.Children)
        {
            leaves += child is BacktestConditionGroup nested ? CountLeaves(nested) : 1;
        }
        return leaves;
    }

    [ObservableProperty]
    private BacktestIndicatorGroupDisplayItem? _selectedGroupItem;

    // ===== Task 6: Comparison Condition builder (Left/Right Focus-Bind state) =====
    // Mirrors IndicatorRegistrationViewModel's own Left/Right Focus-Bind pattern (StockAnalyzer.Avalonia
    // .ViewModels.IndicatorRegistrationViewModel) - structural precedent only, per the parent plan's
    // section 2 reuse audit ("do not modify IndicatorRegistrationViewModel/ScreenerViewModel"). This is
    // deliberately ADDITIVE alongside the pre-existing single-target "track this indicator"
    // SelectedCatalogItem/SelectedIndicatorSettings/AddSelectedIndicatorCommand/AddedIndicators flow
    // above (Task 17, spec §5.3/§9.6) - that flow's own tests (BacktestIndicatorSelectionTests) assert
    // its exact current behavior, so it is left completely untouched rather than replaced. The shared
    // center catalog's SelectedCatalogItem now ALSO feeds whichever condition-builder side
    // (ActiveConditionSide) is focused, via OnSelectedCatalogItemChanged below.

    [ObservableProperty]
    private TargetSide _activeConditionSide = TargetSide.Left;

    [ObservableProperty]
    private bool _isLeftConditionActive = true;

    [ObservableProperty]
    private bool _isRightConditionActive;

    partial void OnActiveConditionSideChanged(TargetSide value)
    {
        IsLeftConditionActive = value == TargetSide.Left;
        IsRightConditionActive = value == TargetSide.Right;
    }

    [RelayCommand]
    private void SelectLeftConditionTarget() => ActiveConditionSide = TargetSide.Left;

    [RelayCommand]
    private void SelectRightConditionTarget()
    {
        if (ConditionTargetMode == RightHandTargetMode.Indicator)
        {
            ActiveConditionSide = TargetSide.Right;
        }
    }

    /// <summary>Only NumericValue/Indicator are offered (safe extension audit, plan section 2: "StringValue
    /// likely unused for Backtest since bars have no string series" - left unused-but-present on the
    /// reused enum rather than silently wiring an unreachable string-comparison path).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddEntryConditionCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddExitConditionCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddBothConditionCommand))]
    private RightHandTargetMode _conditionTargetMode = RightHandTargetMode.NumericValue;

    [ObservableProperty]
    private bool _isConditionRightNumericMode = true;

    [ObservableProperty]
    private bool _isConditionRightIndicatorMode;

    partial void OnConditionTargetModeChanged(RightHandTargetMode value)
    {
        IsConditionRightNumericMode = value == RightHandTargetMode.NumericValue;
        IsConditionRightIndicatorMode = value == RightHandTargetMode.Indicator;
        RefreshConditionAvailability();
    }

    [RelayCommand]
    private void SetConditionRightModeNumeric()
    {
        ConditionTargetMode = RightHandTargetMode.NumericValue;
        ActiveConditionSide = TargetSide.Left;
        RightConditionCatalogItem = null;
        RightConditionSettings = null;
        RightConditionAvailableOutputs.Clear();
    }

    [RelayCommand]
    private void SetConditionRightModeIndicator()
    {
        ConditionTargetMode = RightHandTargetMode.Indicator;
        ActiveConditionSide = TargetSide.Right;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddEntryConditionCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddExitConditionCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddBothConditionCommand))]
    private ScreenerCatalogItem? _leftConditionCatalogItem;

    [ObservableProperty]
    private CoreIndicatorSettings? _leftConditionSettings;

    /// <summary>True while the left side's indicator names a comparison symbol: the note about market time differences below the Add buttons is shown while either side does.</summary>
    [ObservableProperty]
    private bool _isLeftConditionTimingNoteVisible;

    /// <summary>The right side's counterpart of <see cref="IsLeftConditionTimingNoteVisible"/>.</summary>
    [ObservableProperty]
    private bool _isRightConditionTimingNoteVisible;

    partial void OnLeftConditionSettingsChanged(CoreIndicatorSettings? oldValue, CoreIndicatorSettings? newValue)
        => FollowComparisonSymbol(oldValue, newValue);

    partial void OnRightConditionSettingsChanged(CoreIndicatorSettings? oldValue, CoreIndicatorSettings? newValue)
        => FollowComparisonSymbol(oldValue, newValue);

    // The parameter form edits the parameter object in place, so the note follows that object, not only the selection.
    private void FollowComparisonSymbol(CoreIndicatorSettings? previous, CoreIndicatorSettings? current)
    {
        if (previous?.ParameterObject is { } oldParameters) oldParameters.PropertyChanged -= OnConditionParameterChanged;
        if (current?.ParameterObject is { } newParameters) newParameters.PropertyChanged += OnConditionParameterChanged;
        RefreshTimingNotes();
        RefreshConditionAvailability();
    }

    private void OnConditionParameterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ICrossTickerParameter.ComparisonSymbol)) return;
        RefreshTimingNotes();
        RefreshConditionAvailability();
    }

    /// <summary>
    /// Why the configured comparison cannot be added (a two-symbol indicator without its comparison symbol, or on a weekly or monthly frame), or null.
    /// A run whose own bars are not daily is refused when it is run, because the run's time frame can change after the condition was added.
    /// </summary>
    [ObservableProperty]
    private string? _conditionBlockedReason;

    private void RefreshConditionAvailability()
    {
        ConditionBlockedReason = DescribeBlockedCondition();
        AddEntryConditionCommand.NotifyCanExecuteChanged();
        AddExitConditionCommand.NotifyCanExecuteChanged();
        AddBothConditionCommand.NotifyCanExecuteChanged();
    }

    private string? DescribeBlockedCondition()
        => DescribeBlockedSide(LeftConditionCatalogItem, LeftConditionSettings, LeftConditionFrame)
            ?? (ConditionTargetMode == RightHandTargetMode.Indicator
                ? DescribeBlockedSide(RightConditionCatalogItem, RightConditionSettings, RightConditionFrame)
                : null);

    private string? DescribeBlockedSide(ScreenerCatalogItem? item, CoreIndicatorSettings? settings, BacktestConditionFrameOption? frame)
        => item?.IndicatorType is IndicatorType type
            ? DescribeBlockedSide(type, settings?.ParameterObject, frame?.Value, item.DisplayName)
            : null;

    private string? DescribeBlockedSide(IndicatorType type, CoreIndicatorParameterBase? parameters, TimeFrame? frame, string displayName)
        => BacktestComparisonRequests.FirstSideViolation(type, parameters, frame) switch
        {
            BacktestComparisonRule.DailyFrameOnly => _localizationService.GetFormattedString(
                "Backtest_Condition_TwoTickerSideFrame",
                "{0} compares two symbols in a daily backtest. Use D1, W1, MN1 or the run frame on this side.",
                displayName),
            BacktestComparisonRule.SymbolRequired => _localizationService.GetFormattedString(
                "Backtest_Condition_TwoTickerNeedsSymbol",
                "{0} needs a comparison symbol. Enter it in the parameters.",
                displayName),
            _ => null,
        };

    /// <summary>A saved template holds a side the editor would not let the user add (for example a file edited by hand).</summary>
    private sealed class BlockedTemplateException : InvalidOperationException
    {
        public BlockedTemplateException(string reason) : base(reason)
        {
        }
    }

    private void ThrowIfASideIsBlocked(BacktestConditionTree tree)
    {
        foreach ((BacktestConditionSection section, TradeSide tradeSide) in BacktestConditionTree.CanonicalRoots)
        {
            foreach (BacktestConditionSide side in ConditionSeriesEvaluator.CollectActiveSides(tree.Root(section, tradeSide)))
            {
                string displayName = _allIndicatorItems.FirstOrDefault(i => i.IndicatorType == side.IndicatorType)?.DisplayName
                    ?? side.IndicatorType.ToString();
                if (DescribeBlockedSide(side.IndicatorType, side.Parameters, side.Frame, displayName) is { } reason)
                {
                    throw new BlockedTemplateException(reason);
                }
            }
        }
    }

    private static string? DescribeTemplateError(Exception error) => (error as BlockedTemplateException)?.Message;

    partial void OnLeftConditionFrameChanged(BacktestConditionFrameOption value) => RefreshConditionAvailability();

    partial void OnRightConditionFrameChanged(BacktestConditionFrameOption value) => RefreshConditionAvailability();

    private void RefreshTimingNotes()
    {
        IsLeftConditionTimingNoteVisible = BacktestComparisonRequests.NamedSymbol(LeftConditionSettings?.ParameterObject) is not null;
        IsRightConditionTimingNoteVisible = BacktestComparisonRequests.NamedSymbol(RightConditionSettings?.ParameterObject) is not null;
    }

    public ObservableCollection<string> LeftConditionAvailableOutputs { get; } = new();

    [ObservableProperty]
    private string _leftConditionSelectedOutput = IndicatorResult.MainSeriesName;

    [ObservableProperty]
    private bool _hasMultipleLeftConditionOutputs;

    [ObservableProperty]
    private int _leftConditionOffset;

    [ObservableProperty]
    private BacktestConditionFrameOption _leftConditionFrame = new() { DisplayName = "Same as run" };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddEntryConditionCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddExitConditionCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddBothConditionCommand))]
    private ScreenerCatalogItem? _rightConditionCatalogItem;

    [ObservableProperty]
    private CoreIndicatorSettings? _rightConditionSettings;

    public ObservableCollection<string> RightConditionAvailableOutputs { get; } = new();

    [ObservableProperty]
    private string _rightConditionSelectedOutput = IndicatorResult.MainSeriesName;

    [ObservableProperty]
    private bool _hasMultipleRightConditionOutputs;

    [ObservableProperty]
    private int _rightConditionOffset;

    [ObservableProperty]
    private BacktestConditionFrameOption _rightConditionFrame = new() { DisplayName = "Same as run" };

    [ObservableProperty]
    private decimal _conditionRightNumericValue;

    /// <summary>
    /// Task 8b safe extension (docs/sa_implementation_plan_BacktestComparisonSignals sections
    /// 3.4/4.5): entry-price-relative Stop-Loss/Take-Profit, shown as a small "Risk Management"
    /// sub-section near the Role picker. Both null (blank) by default, meaning disabled — an untouched
    /// run is entirely unaffected by this feature, matching <see cref="BacktestRiskManagementSettings"/>'s
    /// own "opt-in, no invented default" shape.
    /// </summary>
    [ObservableProperty]
    private decimal? _riskStopLossPercent;

    [ObservableProperty]
    private decimal? _riskTakeProfitPercent;

    /// <summary>
    /// Safe extension (docs/sa_implementation_plan_BacktestPositionDirectionReversal section 2.1/4):
    /// the trade direction a newly-added Entry/Both condition opens, selected via the Long/Short toggle at
    /// the Entry-button row's left edge. Defaults to Long so an untouched selector still produces the same
    /// <see cref="BacktestConditionEntry.Position"/> default the Core model itself uses.
    /// </summary>
    [ObservableProperty]
    private TradeSide _targetPosition = TradeSide.Long;

    [ObservableProperty]
    private bool _isTargetPositionLong = true;

    [ObservableProperty]
    private bool _isTargetPositionShort;

    partial void OnTargetPositionChanged(TradeSide value)
    {
        IsTargetPositionLong = value == TradeSide.Long;
        IsTargetPositionShort = value == TradeSide.Short;
    }

    [RelayCommand]
    private void SetTargetPositionLong() => TargetPosition = TradeSide.Long;

    [RelayCommand]
    private void SetTargetPositionShort() => TargetPosition = TradeSide.Short;

    /// <summary>Excludes Contains/DoesNotContain (plan section 6: string-oriented operators are not
    /// reachable for an Indicator-only Backtest condition).</summary>
    public ObservableCollection<ComparisonOperator> AvailableConditionOperators { get; } = new(new[]
    {
        ComparisonOperator.GreaterThan,
        ComparisonOperator.GreaterThanOrEqual,
        ComparisonOperator.LessThan,
        ComparisonOperator.LessThanOrEqual,
        ComparisonOperator.Equal,
        ComparisonOperator.NotEqual,
    });

    [ObservableProperty]
    private ComparisonOperator _conditionOperator = ComparisonOperator.GreaterThan;

    /// <summary>Null (index 0, "same as the run's Frame") plus the same D1/W1/MN1 restriction the
    /// Configuration tab's own Frame selector already uses (plan section 4.4 - <c>ParquetDataService</c>
    /// only ever serves those three).</summary>
    public IReadOnlyList<BacktestConditionFrameOption> AvailableConditionFrames { get; }

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ScreenerCatalogItem? _selectedCatalogItem;

    [ObservableProperty]
    private TimeFrame? _selectedFrameOverride;

    [ObservableProperty]
    private string? _unsupportedWarningMessage;

    /// <summary>Editable parameter form for <see cref="SelectedCatalogItem"/> (spec-external UX
    /// request: match the reference Screener/Indicator "Left Target" card, which lets the user review
    /// and adjust an indicator's settings before adding it, instead of always adding silent factory
    /// defaults). Re-seeded from <see cref="IScreenerCatalogProvider.GetDefaultSettings"/> whenever the
    /// selection changes; <see cref="AddSelectedIndicator"/> captures whatever the user left here.</summary>
    [ObservableProperty]
    private CoreIndicatorSettings? _selectedIndicatorSettings;

    /// <summary>Read-only hint shown in place of the registered-indicators list itself (spec-external
    /// UX request: the list moved to the Results tab, alongside the run output it feeds into).</summary>
    [ObservableProperty]
    private string _addedIndicatorsSummary = string.Empty;

    public BacktestIndicatorSelectionViewModel(
        IScreenerCatalogProvider catalogProvider,
        ILocalizationService localizationService,
        IIndicatorFactory? indicatorFactory = null)
        : this(catalogProvider, localizationService, toastService: null, indicatorFactory)
    {
    }

    public BacktestIndicatorSelectionViewModel(
        IScreenerCatalogProvider catalogProvider,
        ILocalizationService localizationService,
        IToastNotificationService? toastService,
        IIndicatorFactory? indicatorFactory = null,
        StockAnalyzer.Core.Services.IStockAnalyzerSettings? settings = null,
        IDialogService? dialogService = null,
        ITemplateService? templateService = null)
    {
        _dialogService = dialogService;
        var defaultBacktestSettings = new StockAnalyzer.Core.Models.Settings.BacktestSettings();
        MaxConditionOffset = settings?.BacktestMaxConditionOffset ?? defaultBacktestSettings.MaxConditionOffset;
        ConditionTree = new BacktestConditionTreeViewModel(
            settings?.BacktestMaxConditionTreeDepth ?? defaultBacktestSettings.MaxConditionTreeDepth,
            settings?.BacktestMaxConditionTreeNodes ?? defaultBacktestSettings.MaxConditionTreeNodes,
            () => _localizationService.GetFormattedString(
                "Backtest_ConditionTree_LimitTooltip",
                "Limit reached: at most {0} levels of nesting and {1} nodes per section.",
                ConditionTree!.MaxDepth,
                ConditionTree.MaxNodes),
            settings?.BacktestMaxConditionGroupNameLength ?? defaultBacktestSettings.MaxConditionGroupNameLength,
            EditConditionGroupAsync,
            () => _localizationService.GetString("Backtest_ConditionTree_StaleEdit"),
            settings?.BacktestConditionDragStartDistance ?? defaultBacktestSettings.ConditionDragStartDistance);
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        ConditionTree.StructureChanged += (_, _) => RefreshConditionTreeTexts();
        RefreshConditionTreeTexts();
        ToastService = toastService ?? new ToastNotificationService();
        ConditionTree.EditRejected += (_, reason) => ToastService.ShowNotification(reason);
        _indicatorFactory = indicatorFactory;
        _templateCrud = templateService != null ? new TemplateCrudHelper<BacktestConditionTemplate>(templateService, ToastService, TemplateType.BacktestCondition) : null;

        AddedIndicators.CollectionChanged += (_, _) => UpdateAddedIndicatorsSummary();
        UpdateAddedIndicatorsSummary();
        LoadCatalog();

        AvailableConditionFrames = new[]
        {
            new BacktestConditionFrameOption { Value = null, DisplayName = _localizationService.GetString("Backtest_Condition_FrameSameAsRun") },
            new BacktestConditionFrameOption { Value = TimeFrame.D1, DisplayName = _localizationService.GetString("Enum_TimeFrame_D1") },
            new BacktestConditionFrameOption { Value = TimeFrame.W1, DisplayName = _localizationService.GetString("Enum_TimeFrame_W1") },
            new BacktestConditionFrameOption { Value = TimeFrame.MN1, DisplayName = _localizationService.GetString("Enum_TimeFrame_MN1") },
        };
        LeftConditionFrame = AvailableConditionFrames[0];
        RightConditionFrame = AvailableConditionFrames[0];
    }

    private void UpdateAddedIndicatorsSummary()
    {
        AddedIndicatorsSummary = _localizationService.GetFormattedString(
            "Backtest_IndicatorSelection_RegisteredSummary",
            "{0} indicator(s) registered - see the Results tab.",
            AddedIndicators.Count);
    }

    private void LoadCatalog()
    {
        var items = _catalogProvider.GetCatalogItemsForBacktest(_indicatorFactory);
        _allIndicatorItems = items
            .Where(i => i.CategoryType == ScreenerItemCategoryType.Indicator)
            .Where(i => i.IndicatorType is not IndicatorType type || !BacktestRunIndicatorEligibility.IsTypeBlocked(type))
            .ToList();

        NavGroups.Clear();
        NavGroups.Add(new BacktestIndicatorGroupDisplayItem { IsAllFilters = true, DisplayName = _localizationService.GetString("Nav_AllFilters") });
        NavGroups.Add(new BacktestIndicatorGroupDisplayItem { IsHeader = true, DisplayName = _localizationService.GetString("Backtest_IndicatorSelection_NavHeader") });

        bool templatesAdded = false;
        var distinctGroups = _allIndicatorItems.Select(i => i.GroupName).Distinct().OrderBy(g => g, StringComparer.Ordinal).ToList();
        foreach (var group in distinctGroups)
        {
            NavGroups.Add(new BacktestIndicatorGroupDisplayItem { DisplayName = group });
            if (string.Equals(group, "Volume", StringComparison.OrdinalIgnoreCase))
            {
                NavGroups.Add(new BacktestIndicatorGroupDisplayItem { IsSeparator = true });
                NavGroups.Add(new BacktestIndicatorGroupDisplayItem
                {
                    IsTemplates = true,
                    DisplayName = _localizationService.GetString("Library_Templates")
                });
                templatesAdded = true;
            }
        }

        if (!templatesAdded)
        {
            NavGroups.Add(new BacktestIndicatorGroupDisplayItem { IsSeparator = true });
            NavGroups.Add(new BacktestIndicatorGroupDisplayItem
            {
                IsTemplates = true,
                DisplayName = _localizationService.GetString("Library_Templates")
            });
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        FilteredItems.Clear();
        IEnumerable<ScreenerCatalogItem> query = _allIndicatorItems;

        if (SelectedGroupItem is { IsStandardItem: true } group)
        {
            query = query.Where(i => i.GroupName == group.DisplayName);
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var aliasQuery = SearchText.Trim();
            query = query.Where(i =>
                i.DisplayName.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
                i.ShortName.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
                IndicatorMethodDiscovery.Matches(i, aliasQuery));
        }

        foreach (var item in query)
        {
            FilteredItems.Add(item);
        }
    }

    partial void OnSelectedGroupItemChanged(BacktestIndicatorGroupDisplayItem? value)
    {
        if (value is { IsHeader: true } or { IsSeparator: true }) return;
        OnPropertyChanged(nameof(IsTemplatesCategory));
        OnPropertyChanged(nameof(IsNotTemplatesCategory));
        if (value is { IsTemplates: true })
        {
            _ = LoadTemplatesAsync();
            return;
        }
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedCatalogItemChanged(ScreenerCatalogItem? value)
    {
        UnsupportedWarningMessage = null;
        SelectedIndicatorSettings = value?.IndicatorType is IndicatorType type
            ? _catalogProvider.GetDefaultSettings(type, _indicatorFactory)
            : null;

        if (value?.IndicatorType is not null)
        {
            BindConditionSide(value, ActiveConditionSide == TargetSide.Left);
        }
    }

    /// <summary>Task 6 condition-builder equivalent of <c>IndicatorRegistrationViewModel.BindToSide</c>
    /// (structural precedent, plan section 2 - that file itself is never modified): seeds whichever side
    /// (Left/Right) is currently focused with the newly-selected catalog item's default settings and
    /// available Output series (<see cref="IScreenerCatalogProvider.GetOutputSeriesNames"/>, plan
    /// section 4.4's Task 6a amendment).
    ///
    /// Bug fix (docs/sa_improvement_plan_BacktestPriceSourceConditionFix): the catalog's
    /// "Price" group has one row per <see cref="PriceType"/> (Open/High/Low/...), all sharing
    /// <see cref="IndicatorType.Price"/> and distinguished only by <see cref="ScreenerCatalogItem.ShortName"/>
    /// - exactly the same shape <c>IndicatorRegistrationViewModel.BindToSide</c> already special-cases.
    /// This method previously had no such special case, so every Price row silently bound to the same
    /// generic default settings (PriceSource always Close) regardless of which row was clicked - a
    /// condition like "High > Low" was actually always "Close > Close". Reusing that exact precedent here
    /// fixes it.</summary>
    private void BindConditionSide(ScreenerCatalogItem catalogItem, bool isLeft)
    {
        if (catalogItem.IndicatorType is not IndicatorType type) return;

        CoreIndicatorSettings? settings;
        IReadOnlyList<string> outputs;
        if (type == IndicatorType.Price)
        {
            PriceType priceType = Enum.TryParse(catalogItem.ShortName, out PriceType parsed) ? parsed : PriceType.Close;
            settings = new CoreIndicatorSettings
            {
                TypeEnum = IndicatorType.Price,
                DisplayName = catalogItem.DisplayName,
                PriceSource = priceType,
                ParameterObject = null,
            };
            outputs = new[] { catalogItem.ShortName };
        }
        else
        {
            settings = _catalogProvider.GetDefaultSettings(type, _indicatorFactory);
            // Causality guard: hide series a backtest must not use (e.g. Ichimoku's ChikouSpan) - see BacktestRunIndicatorEligibility.
            outputs = _catalogProvider.GetOutputSeriesNames(type, _indicatorFactory)
                .Where(outputName => BacktestRunIndicatorEligibility.IsAllowed(type, outputName))
                .ToList();
        }

        if (isLeft)
        {
            LeftConditionCatalogItem = catalogItem;
            LeftConditionSettings = settings;
            LeftConditionAvailableOutputs.Clear();
            foreach (string outputName in outputs) LeftConditionAvailableOutputs.Add(outputName);
            LeftConditionSelectedOutput = LeftConditionAvailableOutputs.FirstOrDefault() ?? IndicatorResult.MainSeriesName;
            HasMultipleLeftConditionOutputs = LeftConditionAvailableOutputs.Count > 1;
        }
        else
        {
            RightConditionCatalogItem = catalogItem;
            RightConditionSettings = settings;
            RightConditionAvailableOutputs.Clear();
            foreach (string outputName in outputs) RightConditionAvailableOutputs.Add(outputName);
            RightConditionSelectedOutput = RightConditionAvailableOutputs.FirstOrDefault() ?? IndicatorResult.MainSeriesName;
            HasMultipleRightConditionOutputs = RightConditionAvailableOutputs.Count > 1;
        }
    }

    private bool CanAddCondition() =>
        LeftConditionCatalogItem?.IndicatorType is not null &&
        (ConditionTargetMode != RightHandTargetMode.Indicator || RightConditionCatalogItem?.IndicatorType is not null) &&
        DescribeBlockedCondition() is null;

    /// <summary>2026-09-18: the separate "Add" button + Role picker were replaced with three
    /// direct action buttons (Entry/Exit/Both) - each commits the currently-configured Left/Right target
    /// state as a new <see cref="BacktestConditionEntry"/> with its own fixed Role in one click, instead
    /// of requiring the user to first pick a Role then press a separate Add button. The AND/OR
    /// LogicalOperator picker was removed at the same time (user request) - every new entry now uses
    /// <see cref="BacktestConditionEntry.LogicalOperator"/>'s own default (<see cref="LogicalOperator.And"/>).</summary>
    [RelayCommand(CanExecute = nameof(CanAddCondition))]
    private void AddEntryCondition() => AddConditionToSection(BacktestConditionSection.Entry);

    [RelayCommand(CanExecute = nameof(CanAddCondition))]
    private void AddExitCondition() => AddConditionToSection(BacktestConditionSection.Exit);

    /// <summary>The "Both" button commits <see cref="BacktestConditionRole.Reversal"/>, not
    /// <see cref="BacktestConditionRole.Both"/> (corrected 2026-09-19, see
    /// docs/sa_implementation_plan_BacktestPositionDirectionReversal section 2.2): the user's
    /// original request for this button — Position-aware Entry/Exit with same-bar reversal when the
    /// opposite side is held — is Reversal's exact definition; Both's own, older side-agnostic meaning is
    /// preserved unconditionally for entries that already carry it (e.g. restored from a pre-existing
    /// saved configuration).</summary>
    [RelayCommand(CanExecute = nameof(CanAddCondition))]
    private void AddBothCondition() => AddConditionToSection(BacktestConditionSection.Reverse);

    /// <summary>
    /// Adds the configured comparison to the tree: section by button, side by <see cref="TargetPosition"/>; the selected group is the target only when its
    /// section and side both match, otherwise the (section, side) root (<see cref="BacktestConditionTreeViewModel.ResolveAddTarget"/>). When the node
    /// limit of that root is reached nothing is added and the limit is reported instead.
    /// </summary>
    private void AddConditionToSection(BacktestConditionSection section)
    {
        if (!CanAddCondition()) return;

        // Same objective, mechanical "unsupported" rejection AddSelectedIndicator already applies
        // (spec §5.3) - a condition side ultimately becomes a StrategyIndicatorRequest too (Task 3), so
        // an unregistered IndicatorType must be rejected here at selection time, not only surfaced as a
        // confusing failure much later when the engine actually runs.
        if (!IsSupported(LeftConditionCatalogItem!) || (ConditionTargetMode == RightHandTargetMode.Indicator && !IsSupported(RightConditionCatalogItem!)))
        {
            UnsupportedWarningMessage = _localizationService.GetString("Backtest_UnsupportedIndicatorMessage");
            return;
        }
        UnsupportedWarningMessage = null;

        BacktestConditionSide left = CreateConditionSide(
            LeftConditionCatalogItem!, LeftConditionSettings, LeftConditionSelectedOutput, LeftConditionFrame.Value, LeftConditionOffset);

        BacktestConditionSide? right = ConditionTargetMode == RightHandTargetMode.Indicator
            ? CreateConditionSide(RightConditionCatalogItem!, RightConditionSettings, RightConditionSelectedOutput, RightConditionFrame.Value, RightConditionOffset)
            : null;

        var newEntry = new BacktestConditionEntry
        {
            Left = left,
            Operator = ConditionOperator,
            TargetMode = ConditionTargetMode,
            RightNumericValue = ConditionRightNumericValue,
            Right = right,
        };
        if (ConditionTree.TryAddLeaf(section, TargetPosition, newEntry) is null)
        {
            ToastService.ShowNotification(_localizationService.GetFormattedString(
                "Backtest_ConditionTree_LimitReached",
                "The condition limit of this section is reached ({0} nodes).",
                ConditionTree.MaxNodes));
            return;
        }

        // Round 2: confirms the add exactly like Indicator Manager/Library's "Active"-toggle
        // flow does (IndicatorSettingsDialogViewModel.AddSelectedLibraryIndicator) - same
        // ToastService.ShowNotification($"{name} {Msg_Added}") shape, no custom notification style.
        string entryDisplay = BacktestConditionEntryDisplayConverter.Instance.Convert(
            newEntry, typeof(string), null, CultureInfo.InvariantCulture) as string ?? string.Empty;
        ToastService.ShowNotification($"{entryDisplay} {_localizationService.GetString("Msg_Added")}");

        ActiveConditionSide = TargetSide.Left;
    }

    private BacktestConditionSide CreateConditionSide(
        ScreenerCatalogItem catalogItem, CoreIndicatorSettings? settings, string outputName, TimeFrame? frame, int offset) => new()
        {
            IndicatorType = catalogItem.IndicatorType!.Value,
            Parameters = settings?.ParameterObject?.Clone(),
            OutputName = _catalogProvider.NormalizeOutputSeriesName(
            catalogItem.IndicatorType!.Value,
            outputName,
            catalogItem.IndicatorType == IndicatorType.Price ? settings?.PriceSource : null,
            _indicatorFactory),
            Offset = offset,
            Frame = frame,
            // Plan docs/sa_improvement_plan_BacktestPriceSourceConditionFix: scoped to the Price
            // catalog rows only - BindConditionSide is the only place that ever sets a meaningful, non-default
            // PriceSource on `settings`, so this stays a strictly-additive fix for the specific broken case
            // (no behavior change for any other indicator type).
            PriceSource = catalogItem.IndicatorType == IndicatorType.Price ? settings?.PriceSource : null,
        };

    /// <summary>
    /// Task 8b: null whenever both fields are blank, so a run/save with the feature untouched never
    /// constructs a <see cref="BacktestRiskManagementSettings"/>/<see cref="BacktestRiskManagementSettingsDto"/>
    /// at all - not just one with both properties null (belt-and-suspenders alongside
    /// <see cref="BacktestRiskManagementSettings.IsEnabled"/>'s own guard on the consuming side).
    /// </summary>
    public BacktestRiskManagementSettings? BuildRiskManagementSettings() =>
        RiskStopLossPercent is null && RiskTakeProfitPercent is null
            ? null
            : new BacktestRiskManagementSettings { StopLossPercent = RiskStopLossPercent, TakeProfitPercent = RiskTakeProfitPercent };

    public BacktestRiskManagementSettingsDto? BuildRiskManagementSettingsDto() =>
        RiskStopLossPercent is null && RiskTakeProfitPercent is null
            ? null
            : new BacktestRiskManagementSettingsDto { StopLossPercent = RiskStopLossPercent, TakeProfitPercent = RiskTakeProfitPercent };

    public void ReplaceRiskManagementSettings(BacktestRiskManagementSettingsDto? dto)
    {
        RiskStopLossPercent = dto?.StopLossPercent;
        RiskTakeProfitPercent = dto?.TakeProfitPercent;
    }

    /// <summary>Objective, mechanical support check - see class remarks. Never guesses at a trading/signal convention.</summary>
    public bool IsSupported(ScreenerCatalogItem item)
    {
        if (item.IndicatorType is null) return false;
        return _indicatorFactory is null || _indicatorFactory.IsRegistered(item.IndicatorType.Value);
    }

    [RelayCommand]
    private void AddSelectedIndicator()
    {
        var item = SelectedCatalogItem;
        if (item?.IndicatorType is null) return;

        if (!IsSupported(item))
        {
            UnsupportedWarningMessage = _localizationService.GetString("Backtest_UnsupportedIndicatorMessage");
            return;
        }

        UnsupportedWarningMessage = null;
        var key = $"{item.ShortName}_{_nextKeySuffix++}";
        AddedIndicators.Add(new BacktestIndicatorSelectionItem(
            key,
            item.IndicatorType.Value,
            item.DisplayName,
            SelectedFrameOverride,
            SelectedIndicatorSettings?.ParameterObject?.Clone()));
    }

    [RelayCommand]
    private void RemoveIndicator(BacktestIndicatorSelectionItem? item)
    {
        if (item is null) return;
        AddedIndicators.Remove(item);
    }

    /// <summary>
    /// Rebuilds <see cref="AddedIndicators"/> from a persisted/restored set (spec §5.5 Save/Restore
    /// round trip, task 14). DisplayName is re-resolved from the current catalog by
    /// <see cref="StockAnalyzer.Core.Models.IndicatorType"/> rather than persisted, since the catalog
    /// (not the saved file) is this app's SSoT for display names; a type that no longer resolves
    /// (catalog changed since the file was saved) falls back to its raw enum name rather than losing
    /// the entry silently.
    /// </summary>
    public void ReplaceAddedIndicators(IEnumerable<BacktestSelectedIndicatorDto> dtos)
    {
        AddedIndicators.Clear();
        foreach (BacktestSelectedIndicatorDto dto in dtos)
        {
            string displayName = _allIndicatorItems.FirstOrDefault(i => i.IndicatorType == dto.Type)?.DisplayName ?? dto.Type.ToString();
            AddedIndicators.Add(new BacktestIndicatorSelectionItem(dto.Key, dto.Type, displayName, dto.Frame, dto.Parameters?.Clone()));
        }
    }

    partial void OnSelectedConditionTemplateChanged(BacktestConditionTemplate? value) => RefreshSelectedTemplatePreview();

    /// <summary>
    /// Rebuilds <see cref="SelectedTemplateConditionPreviewSections"/> from <see cref="SelectedConditionTemplate"/>.
    /// </summary>
    private void RefreshSelectedTemplatePreview()
    {
        SelectedTemplateConditionPreviewSections.Clear();
        OnPropertyChanged(nameof(IsSelectedTemplateEmpty));
        if (SelectedConditionTemplate is not { } template || template.ConditionTree is null) return;

        BacktestConditionTree tree;
        try
        {
            tree = BacktestConditionTreeDtoMapper.ToTree(template.ConditionTree, ConditionTree.MaxDepth);
        }
        catch
        {
            return;
        }

        foreach ((BacktestConditionSection section, TradeSide side) in BacktestConditionTree.CanonicalRoots)
        {
            BacktestConditionGroup root = tree.Root(section, side);
            if (!root.HasLeaf) continue;

            var descriptions = new List<string>();
            CollectLeafDescriptions(root, descriptions);
            if (descriptions.Count > 0)
            {
                string title = FormatSectionTitle(section, side);
                SelectedTemplateConditionPreviewSections.Add(new BacktestTemplatePreviewSection(title, descriptions, true));
            }
        }

        if (template.RiskManagement is { } risk && (risk.StopLossPercent.HasValue || risk.TakeProfitPercent.HasValue))
        {
            var riskItems = new List<string>();
            if (risk.StopLossPercent.HasValue)
            {
                riskItems.Add($"{_localizationService.GetString("Backtest_Field_StopLossPercent")}: {risk.StopLossPercent.Value:P2}");
            }
            if (risk.TakeProfitPercent.HasValue)
            {
                riskItems.Add($"{_localizationService.GetString("Backtest_Field_TakeProfitPercent")}: {risk.TakeProfitPercent.Value:P2}");
            }
            SelectedTemplateConditionPreviewSections.Add(new BacktestTemplatePreviewSection(
                _localizationService.GetString("Backtest_Condition_RiskManagementHeader"),
                riskItems,
                true));
        }

        OnPropertyChanged(nameof(IsSelectedTemplateEmpty));
    }

    private static void CollectLeafDescriptions(BacktestConditionGroup group, List<string> descriptions)
    {
        foreach (IBacktestConditionNode child in group.Children)
        {
            if (child is BacktestConditionLeaf leaf)
            {
                descriptions.Add(BacktestConditionFormatter.Format(leaf.Comparison));
            }
            else if (child is BacktestConditionGroup nested)
            {
                CollectLeafDescriptions(nested, descriptions);
            }
        }
    }

    private string FormatSectionTitle(BacktestConditionSection section, TradeSide side)
    {
        string rootKey = $"Backtest_Template_Root_{BacktestConditionTree.RootName(section, side)}";
        if (_localizationService.TryGetString(rootKey, out string? localizedTitle))
        {
            return localizedTitle;
        }

        return $"{section} ({side})";
    }

    [RelayCommand]
    private async Task SaveTemplateAsync()
    {
        if (_templateCrud == null || _templateCrud.IsBusy) return;
        if (string.IsNullOrWhiteSpace(NewTemplateName)) return;

        BacktestConditionTree tree = ConditionTree.Build();
        int totalLeaves = CountLeavesAcrossRoots(tree);
        if (totalLeaves == 0)
        {
            ToastService.ShowNotification(_localizationService.GetString("Msg_Template_InvalidForSave"));
            return;
        }

        var trimmedName = NewTemplateName.Trim();
        await _templateCrud.SaveAsync(
            trimmedName,
            ConditionTemplates,
            build: existing =>
            {
                var template = existing ?? new BacktestConditionTemplate
                {
                    Id = Guid.NewGuid(),
                    Name = trimmedName,
                    CreatedAt = DateTime.UtcNow
                };
                template.ConditionTree = BacktestConditionTreeDtoMapper.ToDto(tree);
                template.RiskManagement = BuildRiskManagementSettingsDto();
                template.UpdatedAt = DateTime.UtcNow;
                return template;
            },
            commit: (saved, existing) =>
            {
                if (existing == null)
                {
                    ConditionTemplates.Add(saved);
                    SelectedConditionTemplate = saved;
                }
                else if (existing == SelectedConditionTemplate)
                {
                    RefreshSelectedTemplatePreview();
                }
                NewTemplateName = string.Empty;
            });
    }

    private static int CountLeavesAcrossRoots(BacktestConditionTree tree)
    {
        int count = 0;
        foreach ((BacktestConditionSection section, TradeSide side) in BacktestConditionTree.CanonicalRoots)
        {
            count += CountLeaves(tree.Root(section, side));
        }
        return count;
    }

    [RelayCommand]
    private async Task LoadTemplateAsync(BacktestConditionTemplate? template)
    {
        if (_templateCrud == null || _templateCrud.IsBusy || template == null || template.ConditionTree == null) return;

        await _templateCrud.ApplyAsync(
            template,
            append: false,
            apply: t =>
            {
                BacktestConditionTree domainTree = BacktestConditionTreeDtoMapper.ToTree(t.ConditionTree, ConditionTree.MaxDepth);
                ThrowIfASideIsBlocked(domainTree);
                ConditionTree.Load(domainTree);
                ReplaceRiskManagementSettings(t.RiskManagement);
                return Task.CompletedTask;
            },
            describeError: DescribeTemplateError);
    }

    [RelayCommand]
    private async Task AppendTemplateAsync(BacktestConditionTemplate? template)
    {
        if (_templateCrud == null || _templateCrud.IsBusy || template == null || template.ConditionTree == null) return;

        await _templateCrud.ApplyAsync(
            template,
            append: true,
            apply: t =>
            {
                BacktestConditionTree incomingTree = BacktestConditionTreeDtoMapper.ToTree(t.ConditionTree, ConditionTree.MaxDepth);
                ThrowIfASideIsBlocked(incomingTree);

                // Check bounds before applying
                foreach ((BacktestConditionSection section, TradeSide side) in BacktestConditionTree.CanonicalRoots)
                {
                    BacktestConditionGroup incomingRoot = incomingTree.Root(section, side);
                    if (!incomingRoot.HasLeaf) continue;

                    BacktestConditionGroup currentDomainRoot = ConditionTree.Root(section, side).ToDomain();
                    int incomingNodes = BacktestConditionTreeRule.Measure(incomingRoot).NodeCount - 1;
                    int currentNodes = BacktestConditionTreeRule.Measure(currentDomainRoot).NodeCount;

                    if (currentNodes + incomingNodes > ConditionTree.MaxNodes)
                    {
                        throw new InvalidOperationException(_localizationService.GetFormattedString(
                            "Backtest_ConditionTree_LimitReached",
                            "The condition limit of this section is reached ({0} nodes).",
                            ConditionTree.MaxNodes));
                    }
                }

                foreach ((BacktestConditionSection section, TradeSide side) in BacktestConditionTree.CanonicalRoots)
                {
                    BacktestConditionGroup incomingRoot = incomingTree.Root(section, side);
                    if (!incomingRoot.HasLeaf) continue;

                    BacktestConditionGroupViewModel targetRoot = ConditionTree.Root(section, side);
                    foreach (IBacktestConditionNode child in incomingRoot.Children)
                    {
                        AppendNodeToGroup(targetRoot, child);
                    }
                }

                return Task.CompletedTask;
            },
            describeError: DescribeTemplateError);
    }

    private static void AppendNodeToGroup(BacktestConditionGroupViewModel targetGroup, IBacktestConditionNode sourceNode)
    {
        if (sourceNode is BacktestConditionLeaf leaf)
        {
            var leafVm = new BacktestConditionLeafViewModel(BacktestConditionValidator.CloneEntry(leaf.Comparison))
            {
                Parent = targetGroup
            };
            targetGroup.MutableChildren.Add(leafVm);
        }
        else if (sourceNode is BacktestConditionGroup group)
        {
            var groupVm = new BacktestConditionGroupViewModel(targetGroup.Section, targetGroup.Side, isRoot: false, group.Operator)
            {
                Name = group.Name,
                Parent = targetGroup
            };
            foreach (IBacktestConditionNode child in group.Children)
            {
                AppendNodeToGroup(groupVm, child);
            }
            targetGroup.MutableChildren.Add(groupVm);
        }
    }

    [RelayCommand]
    private async Task DeleteTemplateAsync(BacktestConditionTemplate? template)
    {
        if (_templateCrud == null || _templateCrud.IsBusy || template == null) return;

        await _templateCrud.DeleteAsync(
            template,
            ConditionTemplates,
            afterRemove: removed =>
            {
                if (SelectedConditionTemplate == removed)
                {
                    SelectedConditionTemplate = null;
                }
            });
    }

    private async Task LoadTemplatesAsync()
    {
        if (_templateCrud == null) return;
        await _templateCrud.LoadAllAsync(ConditionTemplates);
    }
}
