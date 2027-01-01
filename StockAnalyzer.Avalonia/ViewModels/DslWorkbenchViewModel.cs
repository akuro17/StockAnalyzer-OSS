using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly.Search;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.ViewModels;

/// <summary>Function-list tooltips follow the applied catalog without changing the canonical row identity.</summary>
public sealed class DslCatalogRowTipConverter : global::Avalonia.Data.Converters.IMultiValueConverter
{
    public static readonly DslCatalogRowTipConverter Instance = new();
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count < 2 || values[0] is not CalculatorFunctionInfo row || values[1] is not LocalizedDslFunctionCatalog catalog)
            return null;
        var entry = catalog[row.Name];
        string baseText = string.Concat(entry.Summary, Environment.NewLine, entry.Example);
        if (values.Count >= 3 &&
            values[2] is IReadOnlyDictionary<string, string> warnings &&
            warnings.TryGetValue(row.Name, out string? warningText) &&
            !string.IsNullOrEmpty(warningText))
        {
            return string.Concat(baseText, Environment.NewLine, warningText);
        }

        return baseText;
    }
}

public sealed partial class DslScalarVariableItem : ObservableObject
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _valueText = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    private string? _nameError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValueError))]
    private string? _valueError;

    public bool HasNameError => !string.IsNullOrEmpty(NameError);
    public bool HasValueError => !string.IsNullOrEmpty(ValueError);

    partial void OnNameChanged(string value) => NameError = null;
    partial void OnValueTextChanged(string value) => ValueError = null;
}

public sealed partial class DslArrayVariableItem : ObservableObject
{
    private const int InlinePreviewThreshold = 5;
    private const int InlinePreviewHeadCount = 4;

    public DslArrayVariableItem(string name, IReadOnlyList<decimal> values)
    {
        _name = name;
        Values = values;
    }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    private string? _nameError;

    public bool HasNameError => !string.IsNullOrEmpty(NameError);

    partial void OnNameChanged(string value) => NameError = null;

    public IReadOnlyList<decimal> Values { get; }

    public int Count => Values.Count;

    public string PreviewText => Values.Count == 0
        ? "[]"
        : Values.Count <= InlinePreviewThreshold
            ? "[" + string.Join(", ", Values.Select(v => v.ToString(CultureInfo.InvariantCulture))) + "]"
            : "[" + string.Join(", ", Values.Take(InlinePreviewHeadCount).Select(v => v.ToString(CultureInfo.InvariantCulture))) + $", ... ({Values.Count:N0})]";
}

public sealed partial class DslSymbolBindingItem : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private string _variableName = "close_px";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVariableNameError))]
    private string? _variableNameError;

    public bool HasVariableNameError => !string.IsNullOrEmpty(VariableNameError);

    partial void OnVariableNameChanged(string value) => VariableNameError = null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private string _symbol = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private TimeFrame _timeFrame = TimeFrame.D1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private int _barCount = 500;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private DslSymbolSeriesField _field = DslSymbolSeriesField.Close;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private bool _includePartialBar;

    public string SummaryText => IncludePartialBar
        ? $"{Symbol} ({TimeFrame}, {Field}, {BarCount:N0}, +Partial)"
        : $"{Symbol} ({TimeFrame}, {Field}, {BarCount:N0})";
}

public sealed record DslFunctionCategoryOption(DslFunctionCategory Category, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed partial class DslExpressionRowItem : ObservableObject
{
    private const int DetailPreviewThreshold = 32;
    private const int DetailPreviewHeadCount = 24;

    [ObservableProperty]
    private string _name = "expr1";

    [ObservableProperty]
    private string _expressionText = string.Empty;

    [ObservableProperty]
    private bool _hasEvaluated;

    [ObservableProperty]
    private bool _isOk;

    [ObservableProperty]
    private bool _isArrayResult;

    [ObservableProperty]
    private decimal _scalarValue;

    [ObservableProperty]
    private IReadOnlyList<decimal>? _arrayValues;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string _resultText = string.Empty;

    [ObservableProperty]
    private string _detailText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    private string? _nameError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpressionError))]
    private string? _expressionError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExcelHint))]
    private string? _excelHintText;

    private DslExcelHintSpec? _lastExcelHintSpec;

    [ObservableProperty]
    private string _summaryCountText = "0";

    [ObservableProperty]
    private string _summaryMinText = "—";

    [ObservableProperty]
    private string _summaryMaxText = "—";

    [ObservableProperty]
    private string _summaryMeanText = "—";

    [ObservableProperty]
    private string _summaryLatestText = "—";

    [ObservableProperty]
    private string _errorHeaderText = string.Empty;

    public bool HasNameError => !string.IsNullOrEmpty(NameError);
    public bool HasExpressionError => !string.IsNullOrEmpty(ExpressionError);
    public bool HasExcelHint => !string.IsNullOrEmpty(ExcelHintText);

    partial void OnNameChanged(string value) => NameError = null;
    partial void OnExpressionTextChanged(string value) => ExpressionError = null;

    public void ClearResult()
    {
        HasEvaluated = false;
        IsOk = false;
        IsArrayResult = false;
        ScalarValue = 0m;
        ArrayValues = null;
        StatusText = string.Empty;
        ResultText = string.Empty;
        DetailText = string.Empty;
        ExpressionError = null;
        _lastExcelHintSpec = null;
        ExcelHintText = null;
        ErrorHeaderText = string.Empty;
        ResetSummaryTexts();
    }

    public void ApplyResult(
        ExpressionCalculator.CalculatorBatchResult result,
        Func<DslExcelHintSpec, string>? formatHint = null)
    {
        HasEvaluated = true;
        IsOk = result.IsOk;
        IsArrayResult = result.IsArray;
        ScalarValue = result.ScalarValue;
        ArrayValues = result.ArrayValues;

        if (!result.IsOk)
        {
            StatusText = result.Error?.Code.ToString() ?? "Error";
            ResultText = result.Error?.Message ?? "Evaluation failed.";
            DetailText = ResultText;
            ErrorHeaderText = result.Error is { Position: >= 0 } errHeader
                ? $"{errHeader.Code} (pos {errHeader.Position})"
                : StatusText;
            ExpressionError = result.Error is { Position: >= 0 } errDetail
                ? $"[{errDetail.Code} @ pos {errDetail.Position}] {ResultText}"
                : ResultText;
            if (formatHint is not null &&
                DslExcelAliasCatalog.TryFormatErrorHint(result.Error, ExpressionText, out DslExcelHintSpec hintSpec))
            {
                _lastExcelHintSpec = hintSpec;
                ExcelHintText = formatHint(hintSpec);
            }
            else
            {
                _lastExcelHintSpec = null;
                ExcelHintText = null;
            }
            ResetSummaryTexts();
            return;
        }

        StatusText = "OK";
        ExpressionError = null;
        _lastExcelHintSpec = null;
        ExcelHintText = null;
        ErrorHeaderText = string.Empty;
        if (!result.IsArray)
        {
            string formatted = result.ScalarValue.ToString(CultureInfo.InvariantCulture);
            ResultText = formatted;
            DetailText = formatted;
            ResetSummaryTexts();
            return;
        }

        IReadOnlyList<decimal> vals = result.ArrayValues ?? Array.Empty<decimal>();
        ResultText = $"Array[{vals.Count:N0}]";
        DslArraySummaryResult summary = DslArraySummary.Calculate(vals);
        SummaryCountText = summary.Count.ToString("N0", CultureInfo.InvariantCulture);
        SummaryMinText = FormatOptionalDecimal(summary.Min);
        SummaryMaxText = FormatOptionalDecimal(summary.Max);
        SummaryMeanText = summary.MeanOverflowed ? "— (overflow)" : FormatOptionalDecimal(summary.Mean);
        SummaryLatestText = FormatOptionalDecimal(summary.Latest);

        if (vals.Count == 0)
        {
            DetailText = "[]";
        }
        else if (vals.Count <= DetailPreviewThreshold)
        {
            DetailText = "[" + string.Join(", ", vals.Select(v => v.ToString(CultureInfo.InvariantCulture))) + "]";
        }
        else
        {
            string head = string.Join(", ", vals.Take(DetailPreviewHeadCount).Select(v => v.ToString(CultureInfo.InvariantCulture)));
            DetailText = $"[{head}, ... ({vals.Count:N0} total elements)]";
        }
    }

    internal void RefreshExcelHint(Func<DslExcelHintSpec, string> formatHint)
    {
        if (_lastExcelHintSpec is { } spec)
        {
            ExcelHintText = formatHint(spec);
        }
    }

    private void ResetSummaryTexts()
    {
        SummaryCountText = "0";
        SummaryMinText = "—";
        SummaryMaxText = "—";
        SummaryMeanText = "—";
        SummaryLatestText = "—";
    }

    private static string FormatOptionalDecimal(decimal? value)
        => value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "—";
}

/// <summary>
/// ViewModel for the local StockAnalyzer DSL Workbench window, backed by <see cref="IDslExecutionService"/>,
/// <see cref="IDslWorkbenchFileService"/>, and <see cref="ExpressionCalculator.Functions"/>.
/// </summary>
public sealed partial class DslWorkbenchViewModel : ViewModelBase, IDisposable
{
    public const int ResultExportPreviewThreshold = 32;
    public const string DefaultBindingVariableName = "px";
    public const string DefaultBindingBarCountText = "500";
    private const string DefaultExpressionName = "result1";
    private const string DefaultExpressionText = "sum(arange(1, 11))";
    private const long DefaultFallbackWorkingMemoryBytes = HardwareCapabilitySnapshot.FallbackMinMemoryBytes * 2L;
    private const long ImportBudgetDivisor = 4L;
    private const long BytesPerMebibyte = 1024L * 1024L;
    private static readonly string ImportExtensionList = string.Join(", ", DslWorkbenchFileService.SupportedImportExtensions);
    private static readonly string ImportFormatNames = string.Join(", ", DslWorkbenchFileService.SupportedImportExtensions
        .Select(static extension => extension[1..].ToUpperInvariant()));

    private readonly IDslExecutionService _dslExecutionService;
    private readonly IDslEffectiveDateExecutionService? _effectiveDateExecutionService;
    private readonly IPerformanceProfileService? _performanceProfileService;
    private readonly IDialogService? _dialogService;
    private readonly ILocalizationService? _localizationService;
    private readonly IDispatcherService? _dispatcherService;
    private LocalizedDslFunctionCatalog? _displayCatalog;
    public LocalizedDslFunctionCatalog? DisplayCatalog => _displayCatalog;

    [ObservableProperty]
    private string _catalogLocaleInput = "en";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCatalogLocaleMessage))]
    private string _catalogLocaleMessage = string.Empty;
    public bool HasCatalogLocaleMessage => CatalogLocaleMessage.Length != 0;
    private readonly IDslWorkbenchFileService _fileService;
    private readonly IMarketDataProvider? _marketDataProvider;
    private readonly CancellationTokenSource _tickerLoadCts = new();
    private CancellationTokenSource? _activeRunCts;
    private readonly HashSet<INotifyPropertyChanged> _observedEffectiveDateInputs = new(ReferenceEqualityComparer.Instance);
    private long _effectiveDateInputRevision;
    private bool _effectiveDateRequiresRerun;
    private EffectiveDateExportSnapshot? _effectiveDateExport;
    private string? _initialSeededSymbol;
    private bool _isInitialSeededSymbolUnedited;
    private bool _isApplyingProgrammaticSymbol;
    private bool _isUpdatingAvailableTickers;
    private bool _disposed;

    public DslWorkbenchViewModel(
        IDslExecutionService dslExecutionService,
        IPerformanceProfileService? performanceProfileService = null,
        IDialogService? dialogService = null,
        ILocalizationService? localizationService = null,
        IDispatcherService? dispatcherService = null,
        IDslWorkbenchFileService? fileService = null,
        IMarketDataProvider? marketDataProvider = null,
        IDslEffectiveDateExecutionService? effectiveDateExecutionService = null)
    {
        _dslExecutionService = dslExecutionService ?? throw new ArgumentNullException(nameof(dslExecutionService));
        _effectiveDateExecutionService = effectiveDateExecutionService ?? dslExecutionService as IDslEffectiveDateExecutionService;
        _performanceProfileService = performanceProfileService;
        _dialogService = dialogService;
        _localizationService = localizationService;
        _dispatcherService = dispatcherService;
        _fileService = fileService ?? new DslWorkbenchFileService();
        _marketDataProvider = marketDataProvider;

        if (_performanceProfileService is not null)
        {
            _performanceProfileService.ActiveProfileChanged += OnActiveProfileChanged;
        }

        ExpressionRows.Add(new DslExpressionRowItem
        {
            Name = DefaultExpressionName,
            ExpressionText = DefaultExpressionText,
        });

        ScalarVariables.CollectionChanged += OnScalarVariablesCollectionChanged;
        ArrayVariables.CollectionChanged += OnArrayVariablesCollectionChanged;
        SymbolBindings.CollectionChanged += OnSymbolBindingsCollectionChanged;
        ExpressionRows.CollectionChanged += OnExpressionRowsCollectionChanged;
        EffectiveDateBindings.CollectionChanged += OnEffectiveDateBindingsChanged;
        PropertyChanged += OnEffectiveDateFormChanged;
        RefreshEffectiveDateInputObservers();

        LoadDisplayCatalog();
        ExcelWarningTextsByFunction = BuildExcelWarningTexts();
        if (_localizationService is null or LocalizationService)
        {
            LocalizationManager.Instance.LocaleChanged += OnAppLocaleChanged;
        }
        AvailableFunctionCategories = BuildFunctionCategoryOptions();
        _selectedFunctionCategoryOption = AvailableFunctionCategories[0];

        SelectedExpressionRow = ExpressionRows[0];
        RefreshFunctionFilter();
        RefreshActiveLimits();

        if (_marketDataProvider is not null)
        {
            _ = LoadAvailableTickersAsync(_marketDataProvider, _tickerLoadCts.Token);
        }
    }

    public event Action? RequestClose;

    public ObservableCollection<DslScalarVariableItem> ScalarVariables { get; } = new();
    public ObservableCollection<DslArrayVariableItem> ArrayVariables { get; } = new();
    public ObservableCollection<DslSymbolBindingItem> SymbolBindings { get; } = new();
    public ObservableCollection<DslExpressionRowItem> ExpressionRows { get; } = new();
    public ObservableCollection<DslEffectiveDateScalarBinding> EffectiveDateBindings { get; } = new();
    public IReadOnlyList<string> EffectiveDateDatasets { get; } =
        new[] { KnowledgeExternalDatasetProvider.SearchTagsDataset, KnowledgeExternalDatasetProvider.SearchRelationsDataset };

    [ObservableProperty]
    private bool _effectiveDateEnabled;

    [ObservableProperty]
    private string _effectiveDateVariableName = string.Empty;

    [ObservableProperty]
    private string _effectiveDateSymbol = string.Empty;

    [ObservableProperty]
    private string _effectiveDateDataset = KnowledgeExternalDatasetProvider.SearchTagsDataset;

    [ObservableProperty]
    private string _effectiveDateField = string.Empty;

    [ObservableProperty]
    private string _effectiveDateAsOfText = string.Empty;

    [ObservableProperty]
    private string _effectiveDateInputMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEffectiveDateResults))]
    [NotifyPropertyChangedFor(nameof(EffectiveDateResultSummary))]
    private IReadOnlyList<DslEffectiveDateBindingMetadata> _effectiveDateResultBindings = Array.Empty<DslEffectiveDateBindingMetadata>();

    public bool CanUseEffectiveDate => _effectiveDateExecutionService is not null;
    public bool HasEffectiveDateResults => EffectiveDateResultBindings.Count > 0;

    public string EffectiveDateResultSummary => string.Join(Environment.NewLine, EffectiveDateResultBindings.Select(item =>
        GetLocalizedFormat("DslWorkbench_Pit_ResultFormat", "{0}: {1} {2} · {3} · requested {4}, selected {5}",
            item.VariableName, item.NumericValue, item.UnitOrCurrency, item.CanonicalSymbol,
            item.RequestedEffectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            item.SelectedEffectiveDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                ?? GetLocalizedOrDefault("DslWorkbench_Pit_NoSelectedDate", "no source row"))));
    public ObservableCollection<CalculatorFunctionInfo> FilteredFunctions { get; } = new();
    public ObservableCollection<string> AvailableTickers { get; } = new();

    public IReadOnlyList<TimeFrame> AvailableTimeFrames { get; } = DataServiceTimeFrames.Supported;
    public IReadOnlyList<DslSymbolSeriesField> AvailableSymbolFields { get; } = Enum.GetValues<DslSymbolSeriesField>();
    public IReadOnlyList<DslFunctionCategoryOption> AvailableFunctionCategories { get; }
    public IReadOnlyDictionary<string, string> ExcelWarningTextsByFunction { get; private set; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    [ObservableProperty]
    private CalculatorLimits _effectiveLimits = CalculatorLimits.Default;

    [ObservableProperty]
    private string _limitsSummaryText = string.Empty;

    [ObservableProperty]
    private string _functionSearchText = string.Empty;

    [ObservableProperty]
    private DslFunctionCategoryOption? _selectedFunctionCategoryOption;

    public DslFunctionCategory SelectedFunctionCategory
    {
        get => SelectedFunctionCategoryOption?.Category ?? DslFunctionCategory.All;
        set => SelectedFunctionCategoryOption = AvailableFunctionCategories.FirstOrDefault(c => c.Category == value) ?? AvailableFunctionCategories[0];
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InsertFunctionExampleCommand))]
    private CalculatorFunctionInfo? _selectedFunction;

    public bool HasSelectedFunction => SelectedFunction is not null;
    public string SelectedFunctionSignature => SelectedFunction?.Signature ?? string.Empty;

    public bool SelectedFunctionHasExcelWarning => SelectedFunction is not null &&
        ExcelWarningTextsByFunction.ContainsKey(SelectedFunction.Name);

    public string? SelectedFunctionExcelWarningText => SelectedFunction is not null &&
        ExcelWarningTextsByFunction.TryGetValue(SelectedFunction.Name, out string? warning)
            ? warning
            : null;

    public string SelectedFunctionSummary => SelectedFunction is null ? string.Empty : DisplaySummary(SelectedFunction.Name);

    public string SelectedFunctionExample => SelectedFunction is null ? string.Empty : _displayCatalog?[SelectedFunction.Name].Example ?? string.Empty;

    public string SelectedFunctionCategoryLabel => SelectedFunction is not null &&
        DslFunctionMetadataCatalog.TryGetMetadata(SelectedFunction.Name, out DslFunctionMetadata meta)
            ? GetCategoryDisplayName(meta.Category)
            : string.Empty;

    public string SelectedFunctionReturnKindLabel
    {
        get
        {
            if (SelectedFunction is null)
            {
                return string.Empty;
            }

            return SelectedFunction.ReturnKind switch
            {
                DslFunctionReturnKind.Array => GetLocalizedOrDefault("DslWorkbench_ReturnKind_Array", "Array"),
                DslFunctionReturnKind.ScalarOrArray => GetLocalizedOrDefault("DslWorkbench_ReturnKind_ScalarOrArray", "Scalar / Array"),
                _ => GetLocalizedOrDefault("DslWorkbench_ReturnKind_Scalar", "Scalar"),
            };
        }
    }

    public string SelectedFunctionArgCountText
    {
        get
        {
            if (SelectedFunction is null)
            {
                return string.Empty;
            }

            if (SelectedFunction.IsVariadic)
            {
                return GetLocalizedFormat("DslWorkbench_FuncArgs_VariadicFormat", "{0}+ args", SelectedFunction.MinArguments);
            }

            return SelectedFunction.MinArguments == SelectedFunction.MaxArguments
                ? GetLocalizedFormat("DslWorkbench_FuncArgs_ExactFormat", "{0} arg(s)", SelectedFunction.MinArguments)
                : GetLocalizedFormat("DslWorkbench_FuncArgs_RangeFormat", "{0}..{1} args", SelectedFunction.MinArguments, SelectedFunction.MaxArguments);
        }
    }

    [ObservableProperty]
    private DslExpressionRowItem? _selectedExpressionRow;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunBatchCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelBatchCommand))]
    private bool _isRunning;

    [ObservableProperty]
    private bool _hasBudgetExceededWarning;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _importExportMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingSymbolBindingInput))]
    [NotifyPropertyChangedFor(nameof(PendingSymbolBindingHintText))]
    private string _newBindingVariableName = DefaultBindingVariableName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingSymbolBindingInput))]
    [NotifyPropertyChangedFor(nameof(PendingSymbolBindingHintText))]
    private string _newBindingSymbol = string.Empty;

    [ObservableProperty]
    private TimeFrame _newBindingTimeFrame = TimeFrame.D1;

    [ObservableProperty]
    private string _newBindingBarCountText = DefaultBindingBarCountText;

    [ObservableProperty]
    private DslSymbolSeriesField _newBindingField = DslSymbolSeriesField.Close;

    [ObservableProperty]
    private bool _newBindingIncludePartialBar;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewBindingVariableNameError))]
    private string? _newBindingVariableNameError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewBindingSymbolError))]
    private string? _newBindingSymbolError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewBindingBarCountError))]
    private string? _newBindingBarCountError;

    public bool HasNewBindingVariableNameError => !string.IsNullOrEmpty(NewBindingVariableNameError);
    public bool HasNewBindingSymbolError => !string.IsNullOrEmpty(NewBindingSymbolError);
    public bool HasNewBindingBarCountError => !string.IsNullOrEmpty(NewBindingBarCountError);

    public bool HasSelectedResult => SelectedExpressionRow is { HasEvaluated: true };
    public bool HasSelectedArraySummary => SelectedExpressionRow is { HasEvaluated: true, IsOk: true, IsArrayResult: true };
    public bool HasSelectedError => SelectedExpressionRow is { HasEvaluated: true, IsOk: false };

    public long MaxWorkingMemoryBudgetBytes
    {
        get
        {
            long configured = _performanceProfileService?.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value ?? 0L;
            return configured > 0L ? configured : DefaultFallbackWorkingMemoryBytes;
        }
    }

    public long MaxImportFileBytes => Math.Max(1L, MaxWorkingMemoryBudgetBytes / ImportBudgetDivisor);

    public bool HasScalarVariables => ScalarVariables.Count > 0;
    public bool HasArrayVariables => ArrayVariables.Count > 0;
    public bool HasSymbolBindings => SymbolBindings.Count > 0;
    public bool HasExpressionRows => ExpressionRows.Count > 0;
    public bool IsProfileExpandedLimits => EffectiveLimits.ExpansionMode == DslExpansionMode.ProfileExpanded;
    public string LimitsButtonText => IsProfileExpandedLimits
        ? GetLocalizedOrDefault("DslWorkbench_Btn_LimitsExpanded", "Limits: Expanded ⓘ")
        : GetLocalizedOrDefault("DslWorkbench_Btn_Limits", "Limits ⓘ");

    public bool HasPendingSymbolBindingInput
    {
        get
        {
            if (_isInitialSeededSymbolUnedited)
            {
                return false;
            }

            string symbol = NewBindingSymbol?.Trim() ?? string.Empty;
            if (symbol.Length == 0)
            {
                return false;
            }

            string varName = NewBindingVariableName?.Trim() ?? string.Empty;
            for (int i = 0; i < SymbolBindings.Count; i++)
            {
                DslSymbolBindingItem existing = SymbolBindings[i];
                if (string.Equals(existing.VariableName.Trim(), varName, StringComparison.Ordinal) &&
                    string.Equals(existing.Symbol.Trim(), symbol, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
    }

    public string PendingSymbolBindingHintText => HasPendingSymbolBindingInput
        ? GetLocalizedFormat(
            "DslWorkbench_PendingBindingHintFormat",
            "Pending symbol '{0}' is not registered yet; click Add to include it.",
            NewBindingSymbol.Trim())
        : string.Empty;

    /// <summary>
    /// Seeds <see cref="NewBindingSymbol"/> from the caller's active chart symbol on window open
    /// without surfacing the unregistered-binding warning until the user edits the binding inputs.
    /// </summary>
    public void InitializeInitialSymbol(string? symbol)
    {
        string normalized = symbol?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalized.Length == 0)
        {
            _initialSeededSymbol = null;
            _isInitialSeededSymbolUnedited = false;
            NotifyPendingBindingPropertiesChanged();
            return;
        }

        _initialSeededSymbol = normalized;
        _isInitialSeededSymbolUnedited = true;
        SetNewBindingSymbolProgrammatically(normalized);
        NotifyPendingBindingPropertiesChanged();
    }

    /// <summary>
    /// Applies a symbol confirmed by user input (Enter key or autocomplete dropdown selection),
    /// keeping the unedited startup state intact when confirming the initial seeded symbol as-is.
    /// </summary>
    public void ApplyUserBindingSymbol(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return;
        }

        string normalized = symbol.Trim().ToUpperInvariant();
        if (_isInitialSeededSymbolUnedited &&
            string.Equals(normalized, _initialSeededSymbol, StringComparison.Ordinal))
        {
            if (!string.Equals(NewBindingSymbol, normalized, StringComparison.Ordinal))
            {
                SetNewBindingSymbolProgrammatically(normalized);
            }
            return;
        }

        _isInitialSeededSymbolUnedited = false;
        NewBindingSymbol = normalized;
        NotifyPendingBindingPropertiesChanged();
    }

    public void RefreshActiveLimits()
    {
        EffectiveLimits = _dslExecutionService.GetActiveLimits();
        RefreshLimitsDisplayOnly(EffectiveLimits);
    }

    partial void OnFunctionSearchTextChanged(string value) => RefreshFunctionFilter();
    partial void OnSelectedFunctionCategoryOptionChanged(DslFunctionCategoryOption? value) => RefreshFunctionFilter();
    partial void OnSelectedFunctionChanged(CalculatorFunctionInfo? value) => NotifySelectedFunctionDetailsChanged();
    partial void OnSelectedExpressionRowChanged(DslExpressionRowItem? value) => NotifySelectedResultStatesChanged();

    private void NotifySelectedFunctionDetailsChanged()
    {
        OnPropertyChanged(nameof(HasSelectedFunction));
        OnPropertyChanged(nameof(SelectedFunctionSignature));
        OnPropertyChanged(nameof(SelectedFunctionSummary));
        OnPropertyChanged(nameof(SelectedFunctionExample));
        OnPropertyChanged(nameof(SelectedFunctionCategoryLabel));
        OnPropertyChanged(nameof(SelectedFunctionReturnKindLabel));
        OnPropertyChanged(nameof(SelectedFunctionArgCountText));
        OnPropertyChanged(nameof(SelectedFunctionHasExcelWarning));
        OnPropertyChanged(nameof(SelectedFunctionExcelWarningText));
    }

    partial void OnNewBindingVariableNameChanged(string value)
    {
        NewBindingVariableNameError = null;
        if (_isUpdatingAvailableTickers)
        {
            return;
        }

        if (_isInitialSeededSymbolUnedited)
        {
            _isInitialSeededSymbolUnedited = false;
            NotifyPendingBindingPropertiesChanged();
        }
    }

    partial void OnNewBindingSymbolChanged(string value)
    {
        NewBindingSymbolError = null;
        if (_isApplyingProgrammaticSymbol || _isUpdatingAvailableTickers)
        {
            return;
        }

        if (_isInitialSeededSymbolUnedited &&
            !string.Equals(value?.Trim(), _initialSeededSymbol, StringComparison.OrdinalIgnoreCase))
        {
            _isInitialSeededSymbolUnedited = false;
            NotifyPendingBindingPropertiesChanged();
        }
    }

    partial void OnNewBindingBarCountTextChanged(string value) => NewBindingBarCountError = null;

    private void NotifyPendingBindingPropertiesChanged()
    {
        OnPropertyChanged(nameof(HasPendingSymbolBindingInput));
        OnPropertyChanged(nameof(PendingSymbolBindingHintText));
    }

    private void SetNewBindingSymbolProgrammatically(string value)
    {
        _isApplyingProgrammaticSymbol = true;
        try
        {
            NewBindingSymbol = value;
        }
        finally
        {
            _isApplyingProgrammaticSymbol = false;
        }
    }

    private void NotifySelectedResultStatesChanged()
    {
        OnPropertyChanged(nameof(HasSelectedResult));
        OnPropertyChanged(nameof(HasSelectedArraySummary));
        OnPropertyChanged(nameof(HasSelectedError));
    }

    private void OnActiveProfileChanged(object? sender, PerformanceProfile e)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcherService is not null && !_dispatcherService.CheckAccess())
        {
            _dispatcherService.Post(static state => ((DslWorkbenchViewModel)state!).RefreshActiveProfileInputs(), this);
            return;
        }

        RefreshActiveProfileInputs();
    }

    private void RefreshActiveProfileInputs()
    {
        if (!_disposed)
        {
            MarkEffectiveDateInputChanged();
            RefreshActiveLimits();
        }
    }

    private void LoadDisplayCatalog()
    {
        _displayCatalog = null;
        CatalogLocaleMessage = string.Empty;
        if (!LocalizedDslFunctionCatalog.IsValidLocale(CatalogLocaleInput))
        {
            CatalogLocaleMessage = LocalizationManager.Instance.Get("DslWorkbench_CatalogLocaleInvalid");
        }
        else
        {
            try
            {
                _displayCatalog = LocalizedDslFunctionCatalog.Load(CatalogLocaleInput);
                if (_displayCatalog.MissingKeys.Count != 0)
                    CatalogLocaleMessage = string.Format(CultureInfo.CurrentCulture,
                        LocalizationManager.Instance.Get("DslWorkbench_CatalogLocaleMissing"), _displayCatalog.MissingKeys.Count);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                CatalogLocaleMessage = LocalizationManager.Instance.Get("DslWorkbench_CatalogLocaleUnavailable");
            }
        }
        OnPropertyChanged(nameof(DisplayCatalog));
    }

    private string DisplaySummary(string name)
    {
        if (_displayCatalog is null) return string.Empty;
        // Custom host summaries retain the existing key convention. General GUI strings may be stale
        // after a missing locale and must not supply catalog text in the standard host.
        string text = _displayCatalog[name].Summary;
        return _localizationService is null or LocalizationService || !_displayCatalog.Locale.Equals("en", StringComparison.OrdinalIgnoreCase) ? text
            : GetLocalizedOrDefault(LocalizedDslFunctionCatalog.SummaryKey(name), text);
    }

    [RelayCommand]
    private void ApplyCatalogLocale()
    {
        if (_disposed) return;
        LoadDisplayCatalog();
        ExcelWarningTextsByFunction = BuildExcelWarningTexts();
        OnPropertyChanged(nameof(ExcelWarningTextsByFunction));
        RefreshFunctionFilter();
        NotifySelectedFunctionDetailsChanged();
    }

    private void RefreshFunctionFilter()
    {
        var previous = SelectedFunction;
        FilteredFunctions.Clear();
        if (_displayCatalog is null)
        {
            SelectedFunction = null;
            return;
        }

        DslExcelAliasCatalog.FilterAndRankFunctions(
            ExpressionCalculator.Functions,
            SelectedFunctionCategory,
            FunctionSearchText,
            DisplaySummary,
            name => _displayCatalog[name].Example,
            FilteredFunctions);

        if (previous is not null)
            SelectedFunction = FilteredFunctions.FirstOrDefault(f => string.Equals(f.Name, previous.Name, StringComparison.Ordinal));
    }

    private void OnAppLocaleChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcherService is not null && !_dispatcherService.CheckAccess())
        {
            _dispatcherService.Post(static state => ((DslWorkbenchViewModel)state!).RefreshAppLocaleTexts(), this);
            return;
        }

        RefreshAppLocaleTexts();
    }

    private void RefreshAppLocaleTexts()
    {
        if (_disposed)
        {
            return;
        }

        ExcelWarningTextsByFunction = BuildExcelWarningTexts();
        OnPropertyChanged(nameof(ExcelWarningTextsByFunction));
        NotifySelectedFunctionDetailsChanged();
        for (int i = 0; i < ExpressionRows.Count; i++)
        {
            ExpressionRows[i].RefreshExcelHint(FormatExcelHint);
        }
    }

    private IReadOnlyDictionary<string, string> BuildExcelWarningTexts()
    {
        var map = new Dictionary<string, string>(
            DslExcelAliasCatalog.SemanticWarningsByDslFunction.Count,
            StringComparer.Ordinal);
        foreach (KeyValuePair<string, DslExcelAliasEntry> kv in DslExcelAliasCatalog.SemanticWarningsByDslFunction)
        {
            if (!string.IsNullOrEmpty(kv.Value.WarningKey))
            {
                map[kv.Key] = GetLocalizedOrDefault(kv.Value.WarningKey, kv.Value.ReplacementHint ?? kv.Value.WarningKey);
            }
        }

        return map;
    }

    private string FormatExcelHint(DslExcelHintSpec spec) => spec.HintKey switch
    {
        DslExcelAliasCatalog.HintUseFunctionKey => GetLocalizedFormat(
            spec.HintKey,
            "Excel '{0}' maps to DSL '{1}'.",
            spec.ExcelName,
            spec.DslFunctionName ?? string.Empty),
        DslExcelAliasCatalog.HintUseSyntaxKey => GetLocalizedFormat(
            spec.HintKey,
            "Excel '{0}' maps to DSL '{1}' (syntax: {2}).",
            spec.ExcelName,
            spec.DslFunctionName ?? string.Empty,
            spec.ReplacementHint ?? string.Empty),
        _ => GetLocalizedFormat(
            spec.HintKey,
            "Excel '{0}' is not supported in DSL (alternative: {1}).",
            spec.ExcelName,
            spec.ReplacementHint ?? string.Empty),
    };

    private IReadOnlyList<DslFunctionCategoryOption> BuildFunctionCategoryOptions()
    {
        DslFunctionCategory[] categories = Enum.GetValues<DslFunctionCategory>();
        var list = new DslFunctionCategoryOption[categories.Length];
        for (int i = 0; i < categories.Length; i++)
        {
            list[i] = new DslFunctionCategoryOption(categories[i], GetCategoryOptionDisplayName(categories[i]));
        }

        return list;
    }

    private string GetCategoryOptionDisplayName(DslFunctionCategory category)
    {
        if (category == DslFunctionCategory.Indicators)
        {
            int count = CountFunctionsInCategory(DslFunctionCategory.Indicators);
            return GetLocalizedFormat("DslWorkbench_FuncCat_IndicatorsFormat", "DSL Indicators ({0})", count);
        }

        return GetCategoryDisplayName(category);
    }

    private static int CountFunctionsInCategory(DslFunctionCategory category)
    {
        int count = 0;
        foreach (CalculatorFunctionInfo fn in ExpressionCalculator.Functions)
        {
            if (DslFunctionMetadataCatalog.TryGetMetadata(fn.Name, out DslFunctionMetadata meta) &&
                meta.Category == category)
            {
                count++;
            }
        }

        return count;
    }

    private string GetCategoryDisplayName(DslFunctionCategory category) => category switch
    {
        DslFunctionCategory.All => GetLocalizedOrDefault("DslWorkbench_FuncCat_All", "All Categories"),
        DslFunctionCategory.ElementaryAndBitwise => GetLocalizedOrDefault("DslWorkbench_FuncCat_Elementary", "Math & Bitwise"),
        DslFunctionCategory.TrigonometryAndComplex => GetLocalizedOrDefault("DslWorkbench_FuncCat_TrigComplex", "Trig & Complex"),
        DslFunctionCategory.StatisticsAndProbability => GetLocalizedOrDefault("DslWorkbench_FuncCat_StatsProb", "Stats & Distributions"),
        DslFunctionCategory.SpecialFunctions => GetLocalizedOrDefault("DslWorkbench_FuncCat_Special", "Special Functions"),
        DslFunctionCategory.ArraysAndSeries => GetLocalizedOrDefault("DslWorkbench_FuncCat_ArraysSeries", "Arrays & Time-Series"),
        DslFunctionCategory.MatricesAndLinearAlgebra => GetLocalizedOrDefault("DslWorkbench_FuncCat_MatricesLinalg", "Matrices & Regression"),
        DslFunctionCategory.Indicators => GetLocalizedOrDefault("DslWorkbench_FuncCat_Indicators", "DSL Indicators"),
        DslFunctionCategory.FinanceAndRisk => GetLocalizedOrDefault("DslWorkbench_FuncCat_FinanceRisk", "Finance & Risk"),
        DslFunctionCategory.NumericalAndOptimization => GetLocalizedOrDefault("DslWorkbench_FuncCat_NumericalOpt", "Numerical & Signal"),
        DslFunctionCategory.Geometry => GetLocalizedOrDefault("DslWorkbench_FuncCat_Geometry", "Geometry"),
        DslFunctionCategory.ActivationsAndConditionals => GetLocalizedOrDefault("DslWorkbench_FuncCat_ActivationsCond", "Activations & Logic"),
        _ => category.ToString(),
    };

    [RelayCommand]
    private void AddEffectiveDateBinding()
    {
        if (!EffectiveDateEnabled || !CanUseEffectiveDate || IsRunning)
        {
            return;
        }

        string name = EffectiveDateVariableName.Trim();
        string symbol = EffectiveDateSymbol.Trim();
        string field = EffectiveDateField.Trim();
        if (name.Length == 0 || symbol.Length == 0 || field.Length == 0 ||
            !DateOnly.TryParseExact(EffectiveDateAsOfText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            EffectiveDateInputMessage = GetLocalizedOrDefault(
                "DslWorkbench_Pit_InvalidForm", "Enter a variable, ticker, field and effective date (YYYY-MM-DD).");
            return;
        }

        EffectiveDateBindings.Add(new DslEffectiveDateScalarBinding(name, new(EffectiveDateDataset, field, symbol, date)));
        EffectiveDateVariableName = string.Empty;
        EffectiveDateInputMessage = string.Empty;
    }

    [RelayCommand]
    private void RemoveEffectiveDateBinding(DslEffectiveDateScalarBinding? item)
    {
        if (!IsRunning && item is not null)
        {
            EffectiveDateBindings.Remove(item);
        }
    }

    private bool CanRunBatch() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanRunBatch))]
    private async Task RunBatchAsync()
    {
        bool verifyInputRevision = EffectiveDateEnabled || _effectiveDateExport is not null || _effectiveDateRequiresRerun;
        if (verifyInputRevision)
        {
            RequireEffectiveDateRerun();
        }

        long inputRevision = _effectiveDateInputRevision;
        bool EffectiveDateInputsChanged() => (verifyInputRevision || _effectiveDateRequiresRerun)
            && inputRevision != _effectiveDateInputRevision;
        if (ExpressionRows.Count == 0)
        {
            StatusMessage = GetLocalizedOrDefault("DslWorkbench_Status_NoExpressions", "Add at least one expression to evaluate.");
            return;
        }

        if (!TryBuildRequest(out DslExecutionRequest? request, out string validationError))
        {
            StatusMessage = validationError;
            return;
        }

        DslEffectiveDateScalarBinding[]? effectiveDateBindings = null;
        if (EffectiveDateEnabled)
        {
            if (_effectiveDateExecutionService is null || EffectiveDateBindings.Count == 0)
            {
                StatusMessage = GetLocalizedOrDefault("DslWorkbench_Pit_NoBindings", "Add at least one Effective-Date PIT binding or turn the option off.");
                return;
            }

            effectiveDateBindings = EffectiveDateBindings.ToArray();
        }

        CancelActiveRunInternal();
        var cts = new CancellationTokenSource();
        _activeRunCts = cts;
        IsRunning = true;
        HasBudgetExceededWarning = false;
        StatusMessage = GetLocalizedOrDefault("DslWorkbench_Status_Running", "Evaluating batch...");

        try
        {
            DslEffectiveDateExecutionResult? effectiveDate = null;
            DslExecutionResult result;
            if (effectiveDateBindings is not null)
            {
                effectiveDate = await _effectiveDateExecutionService!.EvaluateWithEffectiveDateAsync(
                    new DslEffectiveDateExecutionRequest(request!, effectiveDateBindings, Purpose: DslEffectiveDatePurpose.StandaloneWorkbench),
                    cts.Token);
                result = effectiveDate.Evaluation;
            }
            else
            {
                result = await _dslExecutionService.EvaluateBatchAsync(request!, cts.Token);
            }

            cts.Token.ThrowIfCancellationRequested();
            if (EffectiveDateInputsChanged())
            {
                ReportEffectiveDateInputChangedDuringRun();
                return;
            }

            if (effectiveDate is not null && (result.Results.Count != request!.Expressions.Count
                || effectiveDate.Bindings.Count != effectiveDateBindings!.Length))
            {
                StatusMessage = GetLocalizedOrDefault("DslWorkbench_Pit_IncompleteBatch",
                    "The Effective-Date PIT batch returned incomplete results. Run it again before exporting.");
                return;
            }

            EffectiveLimits = result.EffectiveLimits;
            RefreshLimitsDisplayOnly(result.EffectiveLimits);

            if (EffectiveDateInputsChanged())
            {
                ReportEffectiveDateInputChangedDuringRun();
                return;
            }

            int errorCount = 0;
            bool budgetExceeded = false;
            int applyCount = Math.Min(ExpressionRows.Count, result.Results.Count);
            DslWorkbenchExportRow[]? effectiveDateRows = effectiveDate is null ? null : new DslWorkbenchExportRow[applyCount];
            for (int i = 0; i < applyCount; i++)
            {
                DslExpressionRowItem row = ExpressionRows[i];
                ExpressionCalculator.CalculatorBatchResult rowResult = result.Results[i];
                if (effectiveDateRows is not null && rowResult.ArrayValues is { } values)
                {
                    // Core has already taken ownership of this batch's arena results. Share
                    // its read-only wrapper with the UI and export instead of copying twice.
                    rowResult = rowResult with { ArrayValues = Array.AsReadOnly(values as decimal[] ?? values.ToArray()) };
                }

                row.ApplyResult(rowResult, FormatExcelHint);
                if (EffectiveDateInputsChanged())
                {
                    ReportEffectiveDateInputChangedDuringRun();
                    return;
                }

                if (effectiveDateRows is not null)
                {
                    var expression = request!.Expressions[i];
                    effectiveDateRows[i] = CaptureExportRow(row, expression.Name, expression.Expression);
                }

                if (!rowResult.IsOk)
                {
                    errorCount++;
                    if (rowResult.Error?.Code == CalculatorErrorCode.BudgetExceeded)
                    {
                        budgetExceeded = true;
                    }
                }
            }

            if (errorCount == 0)
            {
                _effectiveDateRequiresRerun = false;
                if (effectiveDateRows is not null && effectiveDate is not null)
                {
                    var bindings = Array.AsReadOnly(effectiveDate.Bindings.ToArray());
                    _effectiveDateExport = new EffectiveDateExportSnapshot(result.EffectiveLimits.ExpansionMode,
                        Array.AsReadOnly(effectiveDateRows), bindings);
                    EffectiveDateResultBindings = bindings;
                }
            }

            if (EffectiveDateInputsChanged())
            {
                ReportEffectiveDateInputChangedDuringRun();
                return;
            }

            HasBudgetExceededWarning = budgetExceeded;
            NotifySelectedResultStatesChanged();

            StatusMessage = errorCount == 0
                ? GetLocalizedFormat("DslWorkbench_Status_CompletedFormat", "Completed {0} expression(s).", applyCount)
                : GetLocalizedFormat("DslWorkbench_Status_CompletedWithErrorsFormat", "Completed {0} expression(s) with {1} error(s).", applyCount, errorCount);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = GetLocalizedOrDefault("DslWorkbench_Status_Cancelled", "Evaluation cancelled.");
        }
        catch (DslEffectiveDateBindingException ex)
        {
            HasBudgetExceededWarning = ex.Code == DslEffectiveDateBindingError.LimitExceeded;
            string detail = GetLocalizedOrDefault($"DslWorkbench_Pit_Error_{ex.Code}", ex.Message);
            StatusMessage = string.IsNullOrWhiteSpace(ex.VariableName) ? detail : $"{ex.VariableName}: {detail}";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_activeRunCts, cts))
            {
                _activeRunCts = null;
            }

            cts.Dispose();
            IsRunning = false;
        }
    }

    private void RefreshLimitsDisplayOnly(CalculatorLimits limits)
    {
        var shape = limits.GetGeneralMatrixShapeLimits();
        string modeLabel = shape.ExpansionMode == DslExpansionMode.ProfileExpanded
            ? nameof(DslExpansionMode.ProfileExpanded)
            : nameof(DslExpansionMode.StandardContract);
        long importLimitMiB = MaxImportFileBytes / BytesPerMebibyte;
        LimitsSummaryText = GetLocalizedFormat(
            "DslWorkbench_Limits_SummaryFormat",
            "{0} | MaxArray: {1:N0} | Arena: {2:N0} | Ops: {3:N0} | Import Cap: {4:N0} MiB | Matrix axis: {5:N0} | Square: {6:N0} × {6:N0} ({7:N0} elements)",
            modeLabel,
            shape.EffectiveMaxArrayLength,
            limits.MaxArenaElements,
            limits.MaxExecutionOps,
            importLimitMiB,
            shape.MaxAxisLength,
            shape.MaxSquareDimension,
            (long)shape.MaxSquareDimension * shape.MaxSquareDimension);
        OnPropertyChanged(nameof(IsProfileExpandedLimits));
        OnPropertyChanged(nameof(LimitsButtonText));
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void CancelBatch() => CancelActiveRunInternal();

    [RelayCommand]
    private void AddScalarVariable()
    {
        int nextIndex = ScalarVariables.Count + 1;
        string candidate = $"s{nextIndex}";
        while (ScalarVariables.Any(v => string.Equals(v.Name, candidate, StringComparison.Ordinal)))
        {
            nextIndex++;
            candidate = $"s{nextIndex}";
        }

        ScalarVariables.Add(new DslScalarVariableItem { Name = candidate, ValueText = "0" });
    }

    [RelayCommand]
    private void RemoveScalarVariable(DslScalarVariableItem? item)
    {
        if (item is not null)
        {
            ScalarVariables.Remove(item);
        }
    }

    [RelayCommand]
    private void RemoveArrayVariable(DslArrayVariableItem? item)
    {
        if (item is not null)
        {
            ArrayVariables.Remove(item);
        }
    }

    private bool CanClearVariables() => ScalarVariables.Count > 0 || ArrayVariables.Count > 0;

    [RelayCommand(CanExecute = nameof(CanClearVariables))]
    private void ClearVariables()
    {
        int scalarCount = ScalarVariables.Count;
        int arrayCount = ArrayVariables.Count;
        if (scalarCount == 0 && arrayCount == 0)
        {
            return;
        }

        foreach (DslScalarVariableItem scalar in ScalarVariables)
        {
            scalar.NameError = null;
            scalar.ValueError = null;
        }

        foreach (DslArrayVariableItem array in ArrayVariables)
        {
            array.NameError = null;
        }

        ScalarVariables.Clear();
        ArrayVariables.Clear();
        StatusMessage = GetLocalizedFormat(
            "DslWorkbench_Status_VariablesClearedFormat",
            "Cleared {0} scalar and {1} array variable(s).",
            scalarCount,
            arrayCount);
    }

    [RelayCommand]
    private void AddSymbolBinding()
    {
        string varName = NewBindingVariableName?.Trim() ?? string.Empty;
        string symbol = NewBindingSymbol?.Trim().ToUpperInvariant() ?? string.Empty;

        NewBindingVariableNameError = null;
        NewBindingSymbolError = null;
        NewBindingBarCountError = null;

        string? firstError = null;
        if (!ExpressionCalculator.TryValidateDeclaredIdentifier(varName, allowFunctionNameVariables: false, out _))
        {
            string msg = GetLocalizedFormat("DslWorkbench_Error_InvalidBindingVarFormat", "Invalid binding variable name '{0}'.", varName);
            NewBindingVariableNameError = msg;
            firstError ??= msg;
        }

        if (string.IsNullOrWhiteSpace(symbol))
        {
            string msg = GetLocalizedOrDefault("DslWorkbench_Error_SymbolRequired", "Symbol is required for OHLCV binding.");
            NewBindingSymbolError = msg;
            firstError ??= msg;
        }

        if (!int.TryParse(NewBindingBarCountText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int barCount) ||
            barCount < 1 ||
            barCount > EffectiveLimits.MaxArrayLength)
        {
            string msg = GetLocalizedFormat("DslWorkbench_Error_InvalidBarCountFormat", "Bar count must be an integer in [1, {0}].", EffectiveLimits.MaxArrayLength);
            NewBindingBarCountError = msg;
            firstError ??= msg;
        }

        if (firstError is not null)
        {
            StatusMessage = firstError;
            return;
        }

        SymbolBindings.Add(new DslSymbolBindingItem
        {
            VariableName = varName,
            Symbol = symbol,
            TimeFrame = NewBindingTimeFrame,
            BarCount = barCount,
            Field = NewBindingField,
            IncludePartialBar = NewBindingIncludePartialBar,
        });
        _initialSeededSymbol = null;
        _isInitialSeededSymbolUnedited = false;
        SetNewBindingSymbolProgrammatically(string.Empty);
        NewBindingVariableNameError = null;
        NewBindingSymbolError = null;
        NewBindingBarCountError = null;
        NotifyPendingBindingPropertiesChanged();
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void RemoveSymbolBinding(DslSymbolBindingItem? item)
    {
        if (item is not null)
        {
            SymbolBindings.Remove(item);
        }
    }

    [RelayCommand]
    private void AddExpressionRow()
    {
        int nextIndex = ExpressionRows.Count + 1;
        string candidate = $"result{nextIndex}";
        while (ExpressionRows.Any(r => string.Equals(r.Name, candidate, StringComparison.Ordinal)))
        {
            nextIndex++;
            candidate = $"result{nextIndex}";
        }

        var row = new DslExpressionRowItem { Name = candidate, ExpressionText = string.Empty };
        ExpressionRows.Add(row);
        SelectedExpressionRow = row;
    }

    [RelayCommand]
    private void RemoveExpressionRow(DslExpressionRowItem? item)
    {
        DslExpressionRowItem? target = item ?? SelectedExpressionRow;
        if (target is null)
        {
            return;
        }

        int idx = ExpressionRows.IndexOf(target);
        ExpressionRows.Remove(target);
        if (ReferenceEquals(SelectedExpressionRow, target))
        {
            SelectedExpressionRow = ExpressionRows.Count == 0
                ? null
                : ExpressionRows[Math.Clamp(idx, 0, ExpressionRows.Count - 1)];
        }
    }

    [RelayCommand]
    private void MoveExpressionUp(DslExpressionRowItem? item)
    {
        DslExpressionRowItem? target = item ?? SelectedExpressionRow;
        if (target is null) return;
        int idx = ExpressionRows.IndexOf(target);
        if (idx > 0)
        {
            ExpressionRows.Move(idx, idx - 1);
            SelectedExpressionRow = target;
        }
    }

    [RelayCommand]
    private void MoveExpressionDown(DslExpressionRowItem? item)
    {
        DslExpressionRowItem? target = item ?? SelectedExpressionRow;
        if (target is null) return;
        int idx = ExpressionRows.IndexOf(target);
        if (idx >= 0 && idx < ExpressionRows.Count - 1)
        {
            ExpressionRows.Move(idx, idx + 1);
            SelectedExpressionRow = target;
        }
    }

    [RelayCommand]
    private void InsertFunction(CalculatorFunctionInfo? fn)
    {
        CalculatorFunctionInfo? targetFn = fn ?? SelectedFunction;
        if (targetFn is null)
        {
            return;
        }

        if (SelectedExpressionRow is null)
        {
            AddExpressionRow();
        }

        if (SelectedExpressionRow is not null)
        {
            string current = SelectedExpressionRow.ExpressionText ?? string.Empty;
            SelectedExpressionRow.ExpressionText = string.IsNullOrWhiteSpace(current)
                ? targetFn.Signature
                : $"{current} {targetFn.Signature}";
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedFunction))]
    private void InsertFunctionExample()
    {
        string example = SelectedFunction is not null && DslFunctionMetadataCatalog.TryGetMetadata(SelectedFunction.Name, out var meta)
            ? meta.Example : string.Empty;
        if (string.IsNullOrWhiteSpace(example))
        {
            return;
        }

        if (SelectedExpressionRow is null)
        {
            AddExpressionRow();
        }

        if (SelectedExpressionRow is not null)
        {
            string current = SelectedExpressionRow.ExpressionText ?? string.Empty;
            SelectedExpressionRow.ExpressionText = string.IsNullOrWhiteSpace(current)
                ? example
                : $"{current} {example}";
        }
    }

    [RelayCommand]
    private async Task ImportDataFileAsync()
    {
        if (_dialogService is null)
        {
            return;
        }

        string title = GetLocalizedFormat("DslWorkbench_ImportDialog_Title", "Import Array Variables ({0})", ImportFormatNames);
        string? path = await _dialogService.ShowOpenFileDialogAsync(title, DslWorkbenchFileService.SupportedImportExtensions.ToArray());
        if (!string.IsNullOrWhiteSpace(path))
        {
            await ImportArraysFromFileAsync(path);
        }
    }

    [RelayCommand]
    private async Task ExportResultsAsync()
    {
        if (_dialogService is null || !CanExportCurrentResult())
        {
            return;
        }

        string title = GetLocalizedOrDefault("DslWorkbench_ExportDialog_Title", "Export DSL Results (JSON / CSV)");
        string? path = await _dialogService.ShowSaveFileDialogAsync(
            title,
            defaultExtension: "json",
            defaultFilename: "dsl_results.json",
            filters: HasEffectiveDateResults ? ["json"] : ["json", "csv"]);
        if (!string.IsNullOrWhiteSpace(path))
        {
            await ExportResultsToFileAsync(path);
        }
    }

    [RelayCommand]
    private void Close() => RequestClose?.Invoke();

    /// <summary>
    /// Imports array variables from a supported local file after performing a working-memory size pre-check
    /// (<c>fileBytes &lt;= MaxWorkingMemoryBudgetBytes / 4</c>), cumulative element/arena cap checks across existing and newly imported arrays,
    /// and strict finite <see cref="decimal"/> validation.
    /// </summary>
    public async Task<bool> ImportArraysFromFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ImportExportMessage = string.Empty;

        CalculatorLimits limits = _dslExecutionService.GetActiveLimits();
        EffectiveLimits = limits;
        RefreshLimitsDisplayOnly(limits);

        long maxImportBytes = MaxImportFileBytes;
        var existingElementCounts = ArrayVariables.ToDictionary(static a => a.Name, static a => a.Count, StringComparer.Ordinal);
        DslWorkbenchImportResult importResult = await _fileService.ImportArraysAsync(
            filePath,
            maxImportBytes,
            limits,
            existingElementCounts,
            cancellationToken);

        if (!importResult.Succeeded)
        {
            ImportExportMessage = importResult.FailureKind switch
            {
                DslWorkbenchImportFailureKind.FileNotFound => GetLocalizedFormat(
                    "DslWorkbench_Import_FileNotFoundFormat",
                    "Import failed: file not found '{0}'.",
                    filePath ?? string.Empty),
                DslWorkbenchImportFailureKind.ExceededPreCheckLimit => GetLocalizedFormat(
                    "DslWorkbench_Import_ExceededWorkingMemPreCheckFormat",
                    "Import rejected before read: file size ({0:N0} bytes) exceeds working memory safety limit ({1:N0} bytes).",
                    importResult.ActualFileBytes,
                    maxImportBytes),
                DslWorkbenchImportFailureKind.UnsupportedExtension => GetLocalizedFormat(
                    "DslWorkbench_Import_RejectedFormat",
                    "Import rejected: {0}",
                    string.IsNullOrEmpty(importResult.ErrorDetail)
                        ? GetLocalizedFormat("DslWorkbench_Import_MissingExtensionFormat",
                            "Missing file extension. Supported extensions: {0}.", ImportExtensionList)
                        : GetLocalizedFormat("DslWorkbench_Import_UnsupportedExtensionFormat",
                            "Unsupported file extension '{0}'. Supported extensions: {1}.", importResult.ErrorDetail, ImportExtensionList)),
                DslWorkbenchImportFailureKind.Cancelled => GetLocalizedOrDefault(
                    "DslWorkbench_Import_Cancelled",
                    "Import cancelled."),
                _ => GetLocalizedFormat(
                    "DslWorkbench_Import_RejectedFormat",
                    "Import rejected: {0}",
                    importResult.ErrorDetail),
            };
            return false;
        }

        Dictionary<string, decimal[]> parsed = importResult.Arrays!;
        foreach (var kv in parsed)
        {
            UpsertArrayVariable(kv.Key, kv.Value);
        }

        long totalImported = parsed.Values.Sum(static a => (long)a.Length);
        ImportExportMessage = GetLocalizedFormat(
            "DslWorkbench_Import_SuccessFormat",
            "Imported {0} array variable(s) ({1:N0} elements) from '{2}'.",
            parsed.Count,
            totalImported,
            Path.GetFileName(filePath));
        return true;
    }

    /// <summary>
    /// Exports evaluated expression results atomically via <see cref="IDslWorkbenchFileService"/>
    /// to JSON or LF-standardized UTF-8 CSV without any 4 MiB transport truncation.
    /// </summary>
    public async Task<bool> ExportResultsToFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ImportExportMessage = string.Empty;
        if (!CanExportCurrentResult())
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            ImportExportMessage = GetLocalizedOrDefault("DslWorkbench_Export_EmptyPath", "Export failed: output file path is empty.");
            return false;
        }

        EffectiveDateExportSnapshot? effectiveDate = _effectiveDateExport;
        if (effectiveDate is not null && !string.Equals(Path.GetExtension(filePath), ".json", StringComparison.OrdinalIgnoreCase))
        {
            ImportExportMessage = GetLocalizedOrDefault("DslWorkbench_Pit_ExportJsonOnly",
                "Export Effective-Date PIT results as JSON to retain their effective dates and availability warning.");
            return false;
        }

        IReadOnlyList<DslWorkbenchExportRow> snapshotRows = effectiveDate?.Rows ?? ExpressionRows
            .Select(static row => CaptureExportRow(row, row.Name, row.ExpressionText))
            .ToArray();

        try
        {
            if (effectiveDate is not null)
            {
                await _fileService.ExportEffectiveDateResultsAsync(
                    filePath, snapshotRows, effectiveDate.ExpansionMode, effectiveDate.Bindings, cancellationToken);
            }
            else
            {
                await _fileService.ExportResultsAsync(filePath, snapshotRows, EffectiveLimits.ExpansionMode, cancellationToken);
            }

            ImportExportMessage = GetLocalizedFormat(
                "DslWorkbench_Export_SuccessFormat",
                "Exported {0} result item(s) to '{1}'.",
                snapshotRows.Count,
                Path.GetFileName(filePath));
            return true;
        }
        catch (OperationCanceledException)
        {
            ImportExportMessage = GetLocalizedOrDefault("DslWorkbench_Export_Cancelled", "Export cancelled.");
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ImportExportMessage = GetLocalizedFormat("DslWorkbench_Export_FailedFormat", "Export failed: {0}", ex.Message);
            return false;
        }
    }

    private bool CanExportCurrentResult()
    {
        if (!_effectiveDateRequiresRerun)
        {
            return true;
        }

        ImportExportMessage = EffectiveDateRerunMessage();
        return false;
    }

    private static DslWorkbenchExportRow CaptureExportRow(DslExpressionRowItem row, string name, string expression) =>
        new(name, expression, row.HasEvaluated, row.IsOk, row.IsArrayResult, row.ScalarValue,
            row.ArrayValues, row.StatusText, row.ResultText);

    private sealed record EffectiveDateExportSnapshot(
        DslExpansionMode ExpansionMode,
        IReadOnlyList<DslWorkbenchExportRow> Rows,
        IReadOnlyList<DslEffectiveDateBindingMetadata> Bindings);

    private bool TryBuildRequest(out DslExecutionRequest? request, out string errorMessage)
    {
        request = null;
        errorMessage = string.Empty;

        ClearAllItemValidationErrors();

        // Pass 1: count all trimmed identifier occurrences across every declaration scope so all colliding items are flagged.
        var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        CountIdentifier(nameCounts, ScalarVariables.Select(static s => s.Name));
        CountIdentifier(nameCounts, ArrayVariables.Select(static a => a.Name));
        CountIdentifier(nameCounts, SymbolBindings.Select(static b => b.VariableName));
        CountIdentifier(nameCounts, ExpressionRows.Select(static r => r.Name));

        string? firstError = null;
        var scalars = new Dictionary<string, decimal>(ScalarVariables.Count, StringComparer.Ordinal);
        foreach (DslScalarVariableItem item in ScalarVariables)
        {
            string name = item.Name?.Trim() ?? string.Empty;
            if (!ExpressionCalculator.TryValidateDeclaredIdentifier(name, allowFunctionNameVariables: false, out _))
            {
                string msg = GetLocalizedFormat("DslWorkbench_Error_InvalidScalarVarNameFormat", "Invalid scalar variable name '{0}'.", name);
                item.NameError = msg;
                firstError ??= msg;
            }
            else if (nameCounts.TryGetValue(name, out int count) && count > 1)
            {
                string msg = GetLocalizedFormat("DslWorkbench_Error_DuplicateVarFormat", "Duplicate identifier '{0}'.", name);
                item.NameError = msg;
                firstError ??= msg;
            }

            if (!DslWorkbenchFileService.TryParseStrictDecimal(item.ValueText, out decimal val))
            {
                string msg = GetLocalizedFormat("DslWorkbench_Error_InvalidScalarValueFormat", "Scalar variable '{0}' has invalid decimal value '{1}'.", name, item.ValueText);
                item.ValueError = msg;
                firstError ??= msg;
            }
            else if (item.NameError is null)
            {
                scalars[name] = val;
            }
        }

        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(ArrayVariables.Count, StringComparer.Ordinal);
        foreach (DslArrayVariableItem item in ArrayVariables)
        {
            string name = item.Name?.Trim() ?? string.Empty;
            if (!ExpressionCalculator.TryValidateDeclaredIdentifier(name, allowFunctionNameVariables: false, out _))
            {
                string msg = GetLocalizedFormat("DslWorkbench_Error_InvalidArrayVarNameFormat", "Invalid array variable name '{0}'.", name);
                item.NameError = msg;
                firstError ??= msg;
            }
            else if (nameCounts.TryGetValue(name, out int count) && count > 1)
            {
                string msg = GetLocalizedFormat("DslWorkbench_Error_DuplicateVarFormat", "Duplicate identifier '{0}'.", name);
                item.NameError = msg;
                firstError ??= msg;
            }
            else
            {
                arrays[name] = item.Values;
            }
        }

        var bindings = new List<DslSymbolSeriesBinding>(SymbolBindings.Count);
        foreach (DslSymbolBindingItem item in SymbolBindings)
        {
            string varName = item.VariableName?.Trim() ?? string.Empty;
            if (!ExpressionCalculator.TryValidateDeclaredIdentifier(varName, allowFunctionNameVariables: false, out _))
            {
                string msg = GetLocalizedFormat("DslWorkbench_Error_InvalidBindingVarFormat", "Invalid binding variable name '{0}'.", varName);
                item.VariableNameError = msg;
                firstError ??= msg;
            }
            else if (nameCounts.TryGetValue(varName, out int count) && count > 1)
            {
                string msg = GetLocalizedFormat("DslWorkbench_Error_DuplicateVarFormat", "Duplicate identifier '{0}'.", varName);
                item.VariableNameError = msg;
                firstError ??= msg;
            }
            else
            {
                bindings.Add(new DslSymbolSeriesBinding(
                    varName,
                    item.Symbol.Trim(),
                    item.TimeFrame,
                    item.BarCount,
                    item.Field,
                    item.IncludePartialBar));
            }
        }

        var exprs = new List<ExpressionCalculator.CalculatorBatchItem>(ExpressionRows.Count);
        foreach (DslExpressionRowItem row in ExpressionRows)
        {
            string name = row.Name?.Trim() ?? string.Empty;
            if (!ExpressionCalculator.TryValidateDeclaredIdentifier(name, allowFunctionNameVariables: false, out _))
            {
                string msg = GetLocalizedFormat("DslWorkbench_Error_InvalidExprNameFormat", "Invalid expression result name '{0}'.", name);
                row.NameError = msg;
                firstError ??= msg;
            }
            else if (nameCounts.TryGetValue(name, out int count) && count > 1)
            {
                string msg = GetLocalizedFormat("DslWorkbench_Error_DuplicateVarFormat", "Duplicate identifier '{0}'.", name);
                row.NameError = msg;
                firstError ??= msg;
            }
            else
            {
                exprs.Add(new ExpressionCalculator.CalculatorBatchItem(name, row.ExpressionText ?? string.Empty));
            }
        }

        if (firstError is not null)
        {
            errorMessage = firstError;
            return false;
        }

        request = new DslExecutionRequest(
            ScalarVariables: scalars,
            ArrayVariables: arrays,
            Expressions: exprs,
            SymbolBindings: bindings.Count > 0 ? bindings : null);
        return true;
    }

    private void ClearAllItemValidationErrors()
    {
        foreach (DslScalarVariableItem s in ScalarVariables)
        {
            s.NameError = null;
            s.ValueError = null;
        }

        foreach (DslArrayVariableItem a in ArrayVariables)
        {
            a.NameError = null;
        }

        foreach (DslSymbolBindingItem b in SymbolBindings)
        {
            b.VariableNameError = null;
        }

        foreach (DslExpressionRowItem r in ExpressionRows)
        {
            r.NameError = null;
            r.ExpressionError = null;
        }
    }

    private static void CountIdentifier(Dictionary<string, int> counts, IEnumerable<string?> names)
    {
        foreach (string? raw in names)
        {
            string trimmed = raw?.Trim() ?? string.Empty;
            if (trimmed.Length == 0)
            {
                continue;
            }

            counts.TryGetValue(trimmed, out int current);
            counts[trimmed] = current + 1;
        }
    }

    private void UpsertArrayVariable(string name, decimal[] values)
    {
        for (int i = 0; i < ArrayVariables.Count; i++)
        {
            if (string.Equals(ArrayVariables[i].Name, name, StringComparison.Ordinal))
            {
                ArrayVariables[i] = new DslArrayVariableItem(name, values);
                return;
            }
        }

        ArrayVariables.Add(new DslArrayVariableItem(name, values));
    }

    private string GetLocalizedOrDefault(string key, string fallback)
    {
        if (_localizationService is null ||
            !_localizationService.TryGetString(key, out string? localized) ||
            string.IsNullOrEmpty(localized) ||
            string.Equals(localized, key, StringComparison.Ordinal))
        {
            return fallback;
        }

        return localized;
    }

    private string GetLocalizedFormat(string key, string fallbackFormat, params object[] args)
        => string.Format(CultureInfo.InvariantCulture, GetLocalizedOrDefault(key, fallbackFormat), args);

    private void CancelActiveRunInternal()
    {
        CancellationTokenSource? cts = _activeRunCts;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task LoadAvailableTickersAsync(IMarketDataProvider provider, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<string>? tickers = _dispatcherService is not null
                ? await provider.GetAvailableTickersAsync().ConfigureAwait(false)
                : await provider.GetAvailableTickersAsync();

            if (tickers is null || cancellationToken.IsCancellationRequested || _disposed)
            {
                return;
            }

            if (_dispatcherService is not null)
            {
                _dispatcherService.Post(
                    static state => state.Self.ApplyAvailableTickers(state.Tickers, state.Token),
                    (Self: this, Tickers: tickers, Token: cancellationToken));
            }
            else
            {
                ApplyAvailableTickers(tickers, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // Keep manual entry functional even when ticker suggestion retrieval fails.
        }
    }

    private void ApplyAvailableTickers(IReadOnlyList<string> tickers, CancellationToken cancellationToken)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        string preservedSymbol = NewBindingSymbol;
        bool preservedUnedited = _isInitialSeededSymbolUnedited;
        _isUpdatingAvailableTickers = true;
        try
        {
            AvailableTickers.Clear();
            for (int i = 0; i < tickers.Count; i++)
            {
                string ticker = tickers[i];
                if (!string.IsNullOrWhiteSpace(ticker))
                {
                    AvailableTickers.Add(ticker);
                }
            }
        }
        finally
        {
            _isUpdatingAvailableTickers = false;
        }

        // Guard against AutoCompleteBox TwoWay Text clearing when ItemsSource is populated asynchronously.
        if (!string.IsNullOrEmpty(preservedSymbol) &&
            !string.Equals(NewBindingSymbol, preservedSymbol, StringComparison.Ordinal))
        {
            SetNewBindingSymbolProgrammatically(preservedSymbol);
            _isInitialSeededSymbolUnedited = preservedUnedited;
            NotifyPendingBindingPropertiesChanged();
        }
        else if (preservedUnedited && !_isInitialSeededSymbolUnedited)
        {
            _isInitialSeededSymbolUnedited = true;
            NotifyPendingBindingPropertiesChanged();
        }
    }

    private void OnScalarVariablesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnResultInputsCollectionChanged(e);
        OnPropertyChanged(nameof(HasScalarVariables));
        ClearVariablesCommand.NotifyCanExecuteChanged();
    }

    private void OnArrayVariablesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnResultInputsCollectionChanged(e);
        OnPropertyChanged(nameof(HasArrayVariables));
        ClearVariablesCommand.NotifyCanExecuteChanged();
    }

    private void OnSymbolBindingsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnResultInputsCollectionChanged(e);
        OnPropertyChanged(nameof(HasSymbolBindings));
        NotifyPendingBindingPropertiesChanged();
    }

    private void OnExpressionRowsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnResultInputsCollectionChanged(e);
        OnPropertyChanged(nameof(HasExpressionRows));
    }

    private void OnEffectiveDateBindingsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        MarkEffectiveDateInputChanged();

    private void OnEffectiveDateFormChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EffectiveDateEnabled) or nameof(EffectiveDateVariableName)
            or nameof(EffectiveDateSymbol) or nameof(EffectiveDateDataset) or nameof(EffectiveDateField)
            or nameof(EffectiveDateAsOfText))
        {
            if (e.PropertyName == nameof(EffectiveDateEnabled) && EffectiveDateEnabled && IsRunning)
            {
                _effectiveDateRequiresRerun = true;
            }

            MarkEffectiveDateInputChanged();
        }
    }

    private void OnResultInputsCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            RefreshEffectiveDateInputObservers();
        }
        else if (e.Action != NotifyCollectionChangedAction.Move)
        {
            if (e.OldItems is not null)
            {
                foreach (INotifyPropertyChanged item in e.OldItems)
                {
                    bool retained = item switch
                    {
                        DslScalarVariableItem scalar => ScalarVariables.Contains(scalar),
                        DslArrayVariableItem array => ArrayVariables.Contains(array),
                        DslSymbolBindingItem binding => SymbolBindings.Contains(binding),
                        DslExpressionRowItem expression => ExpressionRows.Contains(expression),
                        _ => false
                    };
                    if (!retained && _observedEffectiveDateInputs.Remove(item))
                    {
                        item.PropertyChanged -= OnEffectiveDateInputItemChanged;
                    }
                }
            }

            if (e.NewItems is not null)
            {
                foreach (INotifyPropertyChanged item in e.NewItems)
                {
                    ObserveEffectiveDateInput(item);
                }
            }
        }

        MarkEffectiveDateInputChanged();
    }

    private void RefreshEffectiveDateInputObservers()
    {
        ClearEffectiveDateInputObservers();
        foreach (var item in ScalarVariables.Cast<INotifyPropertyChanged>().Concat(ArrayVariables)
                     .Concat(SymbolBindings).Concat(ExpressionRows))
        {
            ObserveEffectiveDateInput(item);
        }
    }

    private void ObserveEffectiveDateInput(INotifyPropertyChanged item)
    {
        if (_observedEffectiveDateInputs.Add(item))
        {
            item.PropertyChanged += OnEffectiveDateInputItemChanged;
        }
    }

    private void ClearEffectiveDateInputObservers()
    {
        foreach (var item in _observedEffectiveDateInputs)
        {
            item.PropertyChanged -= OnEffectiveDateInputItemChanged;
        }

        _observedEffectiveDateInputs.Clear();
    }

    private void OnEffectiveDateInputItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        bool isInput = sender switch
        {
            DslExpressionRowItem => e.PropertyName is nameof(DslExpressionRowItem.Name)
                or nameof(DslExpressionRowItem.ExpressionText),
            DslScalarVariableItem => e.PropertyName is nameof(DslScalarVariableItem.Name)
                or nameof(DslScalarVariableItem.ValueText),
            DslArrayVariableItem => e.PropertyName == nameof(DslArrayVariableItem.Name),
            DslSymbolBindingItem => e.PropertyName is nameof(DslSymbolBindingItem.VariableName)
                or nameof(DslSymbolBindingItem.Symbol) or nameof(DslSymbolBindingItem.TimeFrame)
                or nameof(DslSymbolBindingItem.BarCount) or nameof(DslSymbolBindingItem.Field)
                or nameof(DslSymbolBindingItem.IncludePartialBar),
            _ => false
        };
        if (isInput)
        {
            MarkEffectiveDateInputChanged();
        }
    }

    private void MarkEffectiveDateInputChanged()
    {
        _effectiveDateInputRevision++;
        if (_effectiveDateExport is not null)
        {
            RequireEffectiveDateRerun();
            if (!IsRunning)
            {
                StatusMessage = EffectiveDateRerunMessage();
            }
        }
    }

    private void RequireEffectiveDateRerun()
    {
        _effectiveDateRequiresRerun = true;
        _effectiveDateExport = null;
        EffectiveDateResultBindings = Array.Empty<DslEffectiveDateBindingMetadata>();
        foreach (var row in ExpressionRows.ToArray())
        {
            if (row.HasEvaluated)
            {
                row.ClearResult();
            }
        }

        NotifySelectedResultStatesChanged();
    }

    private void ReportEffectiveDateInputChangedDuringRun()
    {
        RequireEffectiveDateRerun();
        StatusMessage = GetLocalizedOrDefault("DslWorkbench_Pit_ExpressionsChanged",
            "Inputs changed while the batch was running. Run it again to apply results safely.");
    }

    private string EffectiveDateRerunMessage() => GetLocalizedOrDefault("DslWorkbench_Pit_ExportStale",
        "Effective-Date PIT results are no longer current. Run the batch again before exporting.");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelActiveRunInternal();

        try
        {
            _tickerLoadCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _tickerLoadCts.Dispose();

        ScalarVariables.CollectionChanged -= OnScalarVariablesCollectionChanged;
        ArrayVariables.CollectionChanged -= OnArrayVariablesCollectionChanged;
        SymbolBindings.CollectionChanged -= OnSymbolBindingsCollectionChanged;
        ExpressionRows.CollectionChanged -= OnExpressionRowsCollectionChanged;
        EffectiveDateBindings.CollectionChanged -= OnEffectiveDateBindingsChanged;
        PropertyChanged -= OnEffectiveDateFormChanged;
        ClearEffectiveDateInputObservers();

        if (_performanceProfileService is not null)
        {
            _performanceProfileService.ActiveProfileChanged -= OnActiveProfileChanged;
        }

        if (_localizationService is null or LocalizationService)
        {
            LocalizationManager.Instance.LocaleChanged -= OnAppLocaleChanged;
        }
    }
}
