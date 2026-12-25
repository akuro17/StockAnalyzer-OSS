using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services.Watchlist;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs
{
    public partial class FilterSettingsViewModel : ColumnPickerViewModelBase<ColumnItemViewModel>
    {
        public static readonly HashSet<string> ExcludedFieldKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "IsChecked", "Symbol", "Name"
        };

        private readonly Guid _id;
        private readonly Guid _parentId;
        private readonly FilterSettings _initialSettings;
        private readonly ITemplateService _templateService;
        private readonly RelayCommand _saveCommand;
        private readonly RelayCommand _applyCommand;
        private readonly AsyncRelayCommand _saveTemplateCommand;
        private readonly HashSet<FilterRuleViewModel> _trackedRules = new();
        private bool _hasApplied;
        private bool _isTemplateBusy;

        [ObservableProperty]
        private string _name = string.Empty;

        public ObservableCollection<ColumnItemViewModel> FilteredFields => FilteredItems;

        private readonly ILocalizationService _localizationService;

        public ObservableCollection<FilterRuleViewModel> Rules { get; } = new();

        public IReadOnlyList<ColumnItemViewModel> AvailableFields { get; }
        public IReadOnlyList<FilterColumnGroup> AvailableGroups { get; }

        public ICommand DeleteRuleCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand ApplyCommand { get; }

        [ObservableProperty]
        private FilterTemplate? _selectedTemplate;

        [ObservableProperty]
        private string _newTemplateName = string.Empty;

        public ObservableCollection<FilterTemplate> Templates { get; } = new();
        public ObservableCollection<FilterRulePreviewItem> SelectedTemplateRulesPreview { get; } = new();

        public bool IsTemplatesCategory => SelectedCategory == ColumnCategory.Templates;
        public bool IsNotTemplatesCategory => SelectedCategory != ColumnCategory.Templates;

        public ICommand SaveTemplateCommand { get; }
        public ICommand LoadTemplateCommand { get; }
        public ICommand AppendTemplateCommand { get; }
        public ICommand DeleteTemplateCommand { get; }
        public ICommand AddTemplateRuleCommand { get; }

        public event EventHandler<FilterSettings>? RequestClose;
        public event EventHandler? RequestCancel;
        public event EventHandler<FilterSettings>? RequestApply;

        public Action<FilterSettings>? OnApplyCallback { get; set; }

        public FilterSettingsViewModel(FilterSettings settings, ILocalizationService localizationService, IWatchlistColumnRegistry columnRegistry, ITemplateService? templateService = null)
        {
            _localizationService = localizationService;
            _templateService = templateService ?? new StockAnalyzer.Core.Services.TemplateService();
            if (columnRegistry == null)
            {
                throw new ArgumentNullException(nameof(columnRegistry));
            }

            var allCols = columnRegistry.GetAllColumns();
            if (allCols == null)
            {
                throw new InvalidOperationException("Registry columns cannot be null.");
            }

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var filtered = new List<WatchlistColumnMetadata>();
            foreach (var col in allCols)
            {
                if (col == null || string.IsNullOrWhiteSpace(col.MemberName))
                    continue;

                if (ExcludedFieldKeys.Contains(col.MemberName))
                    continue;

                if (seenKeys.Add(col.MemberName))
                {
                    filtered.Add(col);
                }
            }

            var fields = new List<ColumnItemViewModel>();
            foreach (var col in filtered)
            {
                var displayName = localizationService.GetString(col.HeaderKey);
                if (displayName == col.HeaderKey)
                {
                    displayName = null;
                }
                var itemVM = ColumnItemViewModel.Create(col, false, displayName);
                fields.Add(itemVM);
            }

            AvailableFields = fields
                .OrderBy(f => (int)f.Category)
                .ThenBy(f =>
                {
                    var col = filtered.First(c => c.MemberName == f.MemberName);
                    return col.Priority;
                })
                .ThenBy(f => f.MemberName, StringComparer.Ordinal)
                .ToList()
                .AsReadOnly();

            AvailableGroups = AvailableFields
                .GroupBy(f => f.Category)
                .Select(g =>
                {
                    var categoryName = g.Key.GetLocalizedName(localizationService);
                    var sortedItems = g.OrderBy(f => f.LocalizedHeader, StringComparer.CurrentCultureIgnoreCase).ToList().AsReadOnly();
                    return new FilterColumnGroup(categoryName, sortedItems);
                })
                .ToList()
                .AsReadOnly();

            _id = settings.Id;
            _parentId = settings.ParentId;
            Name = settings.Name;
            _initialSettings = new FilterSettings
            {
                Id = settings.Id,
                ParentId = settings.ParentId,
                Name = settings.Name,
                Rules = settings.Rules.Select(r => r.Clone()).ToList()
            };

            Rules.CollectionChanged += (_, _) => SyncRuleSubscriptions();

            foreach (var rule in settings.Rules)
            {
                var ruleVM = new FilterRuleViewModel(rule, AvailableFields, _localizationService);
                Rules.Add(ruleVM);
            }
            SyncRuleSubscriptions();

            UpdateFilteredItems();

            DeleteRuleCommand = new RelayCommand<FilterRuleViewModel>(DeleteRule);
            _saveCommand = new RelayCommand(Save, CanSaveOrApply);
            SaveCommand = _saveCommand;
            CancelCommand = new RelayCommand(Cancel);
            _applyCommand = new RelayCommand(Apply, CanSaveOrApply);
            ApplyCommand = _applyCommand;

            _saveTemplateCommand = new AsyncRelayCommand(SaveTemplateAsync, CanSaveOrApply);
            SaveTemplateCommand = _saveTemplateCommand;
            LoadTemplateCommand = new AsyncRelayCommand<FilterTemplate?>(LoadTemplateAsync);
            AppendTemplateCommand = new AsyncRelayCommand<FilterTemplate?>(AppendTemplateAsync);
            DeleteTemplateCommand = new AsyncRelayCommand<FilterTemplate?>(DeleteTemplateAsync);
            AddTemplateRuleCommand = new RelayCommand<FilterRule>(AddTemplateRule);

            _ = LoadTemplatesAsync();
        }

        protected override void OnSelectedCategoryChangedCore(ColumnCategory value)
        {
            base.OnSelectedCategoryChangedCore(value);
            OnPropertyChanged(nameof(IsTemplatesCategory));
            OnPropertyChanged(nameof(IsNotTemplatesCategory));
        }

        partial void OnSelectedTemplateChanged(FilterTemplate? value)
        {
            SelectedTemplateRulesPreview.Clear();
            if (value?.RootSettings?.Rules == null) return;
            foreach (var rule in value.RootSettings.Rules)
            {
                SelectedTemplateRulesPreview.Add(new FilterRulePreviewItem(rule, FilterTemplateFormatting.FormatRule(rule)));
            }
        }

        /// <summary>Adds a single template rule to the currently-edited Rules, preserving existing rules.</summary>
        private void AddTemplateRule(FilterRule? rule)
        {
            if (rule == null) return;
            Rules.Add(new FilterRuleViewModel(rule.Clone(), AvailableFields, _localizationService));
        }

        private async Task LoadTemplatesAsync()
        {
            if (_isTemplateBusy) return;
            _isTemplateBusy = true;
            try
            {
                var list = await _templateService.GetAllAsync<FilterTemplate>(TemplateType.Filter);
                Templates.Clear();
                foreach (var t in list)
                {
                    Templates.Add(t);
                }
            }
            finally
            {
                _isTemplateBusy = false;
            }
        }

        /// <summary>Saves the currently-edited Rules (this dialog has no Children to capture) as a named FilterTemplate, sharing the same store as the tree-level subtree templates.</summary>
        private async Task SaveTemplateAsync()
        {
            if (_isTemplateBusy || string.IsNullOrWhiteSpace(NewTemplateName) || !CanSaveOrApply()) return;

            _isTemplateBusy = true;
            try
            {
                var trimmedName = NewTemplateName.Trim();
                var existing = Templates.FirstOrDefault(t => string.Equals(t.Name, trimmedName, StringComparison.OrdinalIgnoreCase));

                var template = new FilterTemplate
                {
                    Name = trimmedName,
                    RootSettings = new FilterSettings { Rules = Rules.Select(r => r.ToModel()).ToList() }
                };
                if (existing != null)
                {
                    template.Id = existing.Id;
                    template.CreatedAt = existing.CreatedAt;
                }

                var validation = await _templateService.ValidateAsync(template);
                if (!validation.IsValid) return;

                await _templateService.SaveAsync(template);
                if (existing == null)
                {
                    Templates.Add(template);
                }
                else
                {
                    Templates[Templates.IndexOf(existing)] = template;
                }
            }
            finally
            {
                _isTemplateBusy = false;
            }
        }

        /// <summary>Replaces the currently-edited Rules with the template's rules (Children, if any, are ignored since this dialog only edits a single node's Rules).</summary>
        private Task LoadTemplateAsync(FilterTemplate? template)
        {
            if (template?.RootSettings == null) return Task.CompletedTask;

            Rules.Clear();
            foreach (var rule in template.RootSettings.Rules)
            {
                Rules.Add(new FilterRuleViewModel(rule.Clone(), AvailableFields, _localizationService));
            }
            return Task.CompletedTask;
        }

        /// <summary>Adds the template's rules to the currently-edited Rules, preserving existing rules.</summary>
        private Task AppendTemplateAsync(FilterTemplate? template)
        {
            if (template?.RootSettings == null) return Task.CompletedTask;

            foreach (var rule in template.RootSettings.Rules)
            {
                Rules.Add(new FilterRuleViewModel(rule.Clone(), AvailableFields, _localizationService));
            }
            return Task.CompletedTask;
        }

        private async Task DeleteTemplateAsync(FilterTemplate? template)
        {
            if (template == null) return;

            await _templateService.DeleteAsync(TemplateType.Filter, template.Id);
            Templates.Remove(template);
            if (SelectedTemplate == template)
            {
                SelectedTemplate = null;
            }
        }

        protected override void UpdateFilteredItems()
        {
            FilteredItems.Clear();
            if (SelectedCategory == ColumnCategory.Templates) return;

            var query = SearchQuery?.Trim() ?? string.Empty;

            IEnumerable<ColumnItemViewModel> items = AvailableFields;
            if (SelectedCategory != ColumnCategory.All)
            {
                items = items.Where(f => f.Category == SelectedCategory);
            }

            if (!string.IsNullOrEmpty(query))
            {
                items = items.Where(f => f.LocalizedHeader.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                         f.MemberName.Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            // Sort alphabetically by LocalizedHeader
            items = items.OrderBy(f => f.LocalizedHeader, StringComparer.CurrentCultureIgnoreCase);

            foreach (var item in items)
            {
                FilteredItems.Add(item);
            }
        }

        private void DeleteRule(FilterRuleViewModel? rule)
        {
            if (rule != null)
            {
                Rules.Remove(rule);
            }
        }

        /// <summary>
        /// Adds a new rule for <paramref name="fieldName"/> initialized with the canonical default mode and operator for its field kind.
        /// </summary>
        public void AddRuleForField(string fieldName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
            var kind = FilterRuleViewModel.ResolveFieldKind(fieldName);
            var mode = kind == FilterFieldKind.Numeric ? "Numeric" : "String";
            var defaultOperator = FilterOperatorCatalog.EditorOperatorsFor(kind)[0];
            var rule = new FilterRule
            {
                Field = fieldName,
                Operator = defaultOperator,
                Value = string.Empty,
                IsCompareToField = false,
                CompareMode = mode
            };
            Rules.Add(new FilterRuleViewModel(rule, AvailableFields, _localizationService));
        }

        private void SyncRuleSubscriptions()
        {
            var current = new HashSet<FilterRuleViewModel>(Rules);
            foreach (var tracked in _trackedRules.ToList())
            {
                if (!current.Contains(tracked))
                {
                    tracked.PropertyChanged -= OnRulePropertyChanged;
                    _trackedRules.Remove(tracked);
                }
            }

            foreach (var rule in Rules)
            {
                if (_trackedRules.Add(rule))
                {
                    rule.PropertyChanged += OnRulePropertyChanged;
                }
            }

            RefreshValidationCommands();
        }

        private void OnRulePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(FilterRuleViewModel.HasProblem))
            {
                RefreshValidationCommands();
            }
        }

        private bool CanSaveOrApply() => Rules.All(r => !r.HasProblem);

        public string? ValidationSummaryToolTip =>
            CanSaveOrApply() ? null : _localizationService.GetString("FilterSettings_SaveDisabled_HasProblems");

        public string SaveTemplateToolTip =>
            CanSaveOrApply()
                ? _localizationService.GetString("ColumnChooser_Btn_SaveTemplate")
                : _localizationService.GetString("FilterSettings_SaveDisabled_HasProblems");

        private void RefreshValidationCommands()
        {
            _saveCommand?.NotifyCanExecuteChanged();
            _applyCommand?.NotifyCanExecuteChanged();
            _saveTemplateCommand?.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ValidationSummaryToolTip));
            OnPropertyChanged(nameof(SaveTemplateToolTip));
        }

        private void Save()
        {
            if (string.IsNullOrWhiteSpace(Name)) return;

            var result = new FilterSettings
            {
                Id = _id,
                ParentId = _parentId,
                Name = Name.Trim(),
                Rules = Rules.Select(r => r.ToModel()).ToList()
            };

            RequestClose?.Invoke(this, result);
        }

        private void Cancel()
        {
            if (_hasApplied)
            {
                RequestApply?.Invoke(this, _initialSettings);
                OnApplyCallback?.Invoke(_initialSettings);
            }
            RequestCancel?.Invoke(this, EventArgs.Empty);
        }

        private void Apply()
        {
            if (string.IsNullOrWhiteSpace(Name)) return;

            var result = new FilterSettings
            {
                Id = _id,
                ParentId = _parentId,
                Name = Name.Trim(),
                Rules = Rules.Select(r => r.ToModel()).ToList()
            };

            _hasApplied = true;
            RequestApply?.Invoke(this, result);
            OnApplyCallback?.Invoke(result);
        }
    }

    public class FilterColumnGroup
    {
        public string GroupName { get; }
        public IReadOnlyList<ColumnItemViewModel> Items { get; }

        public FilterColumnGroup(string groupName, IReadOnlyList<ColumnItemViewModel> items)
        {
            GroupName = groupName;
            Items = items;
        }
    }

    public class FilterRulePreviewItem
    {
        public FilterRule Rule { get; }
        public string DisplayText { get; }

        public FilterRulePreviewItem(FilterRule rule, string displayText)
        {
            Rule = rule;
            DisplayText = displayText;
        }
    }

    public partial class FilterRuleViewModel : ObservableObject
    {
        [ObservableProperty]
        private string _field = "Tag";

        private readonly IReadOnlyList<ColumnItemViewModel> _availableFields;
        private readonly ILocalizationService _localizationService;

        public ColumnItemViewModel? SelectedField
        {
            get => _availableFields.FirstOrDefault(f => f.MemberName == Field);
            set
            {
                if (value != null && value.MemberName != Field)
                {
                    Field = value.MemberName;
                    OnPropertyChanged();
                }
            }
        }

        private string _operator = "*=";

        public string Operator
        {
            get => _operator;
            set
            {
                // Avalonia ComboBox clears SelectedItem to null during ItemsSource swaps or when binding
                // an unrecognized spelling; ignore null so the underlying rule spelling is preserved.
                if (value is null || string.Equals(_operator, value, StringComparison.Ordinal))
                {
                    return;
                }

                // Choosing an offered operator while the old one was only kept for display: drop the old one from the list.
                bool leavesUnofferedOperator = !IsOffered(_operator) && IsOffered(value);
                _operator = value;
                OnPropertyChanged();
                NotifyOperatorDependents();
                if (leavesUnofferedOperator)
                {
                    // Swap the list first, then re-notify the selection so that the ComboBox does not lose it.
                    OnPropertyChanged(nameof(OperatorsForField));
                    OnPropertyChanged();
                }

                if (!_isInitializing)
                {
                    DiscardUnusedOperands();
                    Revalidate();
                }
            }
        }

        [ObservableProperty]
        private string _value = string.Empty;

        /// <summary>Upper bound of a range operator; the lower bound is <see cref="Value"/>.</summary>
        [ObservableProperty]
        private string? _secondaryValue;

        [ObservableProperty]
        private bool _isCompareToField;

        [ObservableProperty]
        private string _compareMode = "Numeric"; // "Numeric", "String", "Indicator"

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsNumericValueVisible))]
        private bool _isNumericMode = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsStringValueVisible))]
        private bool _isStringMode = false;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsRangeValueVisible))]
        private bool _isIndicatorMode = false;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasProblem))]
        private string? _problemText;

        public bool HasProblem => !string.IsNullOrEmpty(ProblemText);

        public string OperatorHint
        {
            get
            {
                if (ResolveFieldKind(Field) == FilterFieldKind.Tag && !IsNumericMode)
                {
                    return _localizationService.GetString("FilterSettings_OperatorHint_Tag");
                }

                return EffectiveKind() == FilterFieldKind.Numeric
                    ? _localizationService.GetString("FilterSettings_OperatorHint_Numeric")
                    : _localizationService.GetString("FilterSettings_OperatorHint_Text");
            }
        }

        public string NumericModeToolTip => CanSetNumericMode
            ? _localizationService.GetString("FilterSettings_ToolTip_NumericInputMode")
            : _localizationService.GetString("FilterSettings_ToolTip_NumericModeDisabled");

        public string TextModeToolTip => CanSetStringMode
            ? _localizationService.GetString("FilterSettings_ToolTip_TextInputMode")
            : _localizationService.GetString("FilterSettings_ToolTip_TextModeDisabled");

        public bool IsUnaryOperator => FilterOperatorCatalog.GetArity(Operator) == FilterOperatorArity.Unary;

        public bool IsRangeOperator => FilterOperatorCatalog.GetArity(Operator) == FilterOperatorArity.Range;

        public bool CanSetIndicatorMode => FilterOperatorCatalog.SupportsFieldComparison(Operator);

        public bool IsNumericValueVisible => IsNumericMode && !IsUnaryOperator && !IsRangeOperator;

        public bool IsStringValueVisible => IsStringMode && !IsUnaryOperator && !IsRangeOperator;

        public bool IsRangeValueVisible => IsRangeOperator && !IsIndicatorMode;

        public string IndicatorModeToolTip => CanSetIndicatorMode
            ? _localizationService.GetString("FilterSettings_ToolTip_IndicatorCompareMode")
            : _localizationService.GetString("FilterSettings_ToolTip_IndicatorModeDisabled");

        // An operand the operator does not use has no input on screen, so it must not survive unseen.
        private void DiscardUnusedOperands()
        {
            if (IsUnaryOperator)
            {
                Value = string.Empty;
            }

            if (!IsRangeOperator)
            {
                SecondaryValue = null;
            }
        }

        private void NotifyOperatorDependents()
        {
            OnPropertyChanged(nameof(IsUnaryOperator));
            OnPropertyChanged(nameof(IsRangeOperator));
            OnPropertyChanged(nameof(IsRangeValueVisible));
            OnPropertyChanged(nameof(CanSetIndicatorMode));
            OnPropertyChanged(nameof(IsNumericValueVisible));
            OnPropertyChanged(nameof(IsStringValueVisible));
            OnPropertyChanged(nameof(IndicatorModeToolTip));
        }

        private bool _isModeSetByUser = false;
        private readonly bool _isInitializing;
        private bool _isTransitioning;
        private FilterFieldKind _activeKind;
        private bool _activeIsIndicatorMode;

        /// <summary>
        /// Resolves the <see cref="FilterFieldKind"/> via Core SSoT, falling back to <see cref="DefaultTextColumnNames"/>
        /// only when the field name is unknown to <see cref="TickerRow"/>.
        /// </summary>
        public static FilterFieldKind ResolveFieldKind(string? field)
        {
            if (FilterRuleValidator.TryGetFieldKind(field, out var knownKind))
            {
                return knownKind;
            }

            return !string.IsNullOrEmpty(field) && DefaultTextColumnNames.Contains(field)
                ? FilterFieldKind.Text
                : FilterFieldKind.Numeric;
        }

        private FilterFieldKind EffectiveKind()
        {
            if (IsIndicatorMode)
            {
                return ResolveFieldKind(Field);
            }

            if (FilterRuleValidator.TryGetFieldKind(Field, out var knownKind))
            {
                return knownKind;
            }

            return IsStringMode ? FilterFieldKind.Text : FilterFieldKind.Numeric;
        }

        public bool CanSetNumericMode => !FilterRuleValidator.TryGetFieldKind(Field, out var knownKind) || knownKind == FilterFieldKind.Numeric;

        public bool CanSetStringMode => !FilterRuleValidator.TryGetFieldKind(Field, out var knownKind) || knownKind != FilterFieldKind.Numeric;

        partial void OnCompareModeChanged(string value)
        {
            SyncModeFlags(value);
            if (_isInitializing || _isTransitioning)
            {
                return;
            }

            ApplyKindTransition();
        }

        private void SyncModeFlags(string mode)
        {
            IsNumericMode = string.Equals(mode, "Numeric", StringComparison.OrdinalIgnoreCase);
            IsStringMode = string.Equals(mode, "String", StringComparison.OrdinalIgnoreCase);
            IsIndicatorMode = string.Equals(mode, "Indicator", StringComparison.OrdinalIgnoreCase);
            IsCompareToField = IsIndicatorMode;
        }

        public ColumnItemViewModel? SelectedTargetField
        {
            get => _availableFields.FirstOrDefault(f => f.MemberName == Value);
            set
            {
                if (value != null && value.MemberName != Value)
                {
                    Value = value.MemberName;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// Fallback set of text column names used only when a field is not registered on <see cref="TickerRow"/>.
        /// </summary>
        public static readonly HashSet<string> DefaultTextColumnNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Symbol", "Name", "Sector", "Industry", "Region", "Tag", "QuoteType", "RecommendationKey"
        };

        /// <summary>
        /// The operators of the active kind and mode. The operator of the rule is always in the list, even when the mode does not offer it
        /// (a stored rule keeps the operator it was saved with, next to its problem text): a ComboBox shows nothing for a selection its list lacks.
        /// </summary>
        public IReadOnlyList<string> OperatorsForField
        {
            get
            {
                IReadOnlyList<string> offered = EditorOperators(EffectiveKind(), IsIndicatorMode);
                return string.IsNullOrEmpty(_operator) || offered.Contains(_operator, StringComparer.Ordinal)
                    ? offered
                    : new List<string>(offered) { _operator };
            }
        }

        private bool IsOffered(string op) => EditorOperators(EffectiveKind(), IsIndicatorMode).Contains(op, StringComparer.Ordinal);

        // Indicator mode offers only the operators whose operand may name another field.
        private static IReadOnlyList<string> EditorOperators(FilterFieldKind kind, bool isIndicatorMode) => isIndicatorMode
            ? FilterOperatorCatalog.BinaryEditorOperatorsFor(kind)
            : FilterOperatorCatalog.EditorOperatorsFor(kind);

        partial void OnFieldChanged(string value)
        {
            if (_isInitializing)
            {
                return;
            }

            if (!IsIndicatorMode)
            {
                if (FilterRuleValidator.TryGetFieldKind(value, out var knownKind))
                {
                    string targetMode = knownKind == FilterFieldKind.Numeric ? "Numeric" : "String";
                    if (!string.Equals(CompareMode, targetMode, StringComparison.Ordinal))
                    {
                        _isTransitioning = true;
                        try
                        {
                            CompareMode = targetMode;
                        }
                        finally
                        {
                            _isTransitioning = false;
                        }
                    }
                }
                else if (!_isModeSetByUser && DefaultTextColumnNames.Contains(value)
                         && !string.Equals(CompareMode, "String", StringComparison.OrdinalIgnoreCase))
                {
                    _isTransitioning = true;
                    try
                    {
                        CompareMode = "String";
                    }
                    finally
                    {
                        _isTransitioning = false;
                    }
                }
            }

            ApplyKindTransition();
            OnPropertyChanged(nameof(SelectedField));
            OnPropertyChanged(nameof(CanSetNumericMode));
            OnPropertyChanged(nameof(CanSetStringMode));
            OnPropertyChanged(nameof(NumericModeToolTip));
            OnPropertyChanged(nameof(TextModeToolTip));
        }

        private void ApplyKindTransition()
        {
            FilterFieldKind previousKind = _activeKind;
            FilterFieldKind nextKind = EffectiveKind();
            bool previousIsIndicatorMode = _activeIsIndicatorMode;
            bool listChanged = previousKind != nextKind || previousIsIndicatorMode != IsIndicatorMode;
            string targetOperator = _operator;

            if (listChanged)
            {
                IReadOnlyList<string> previousOps = EditorOperators(previousKind, previousIsIndicatorMode);
                IReadOnlyList<string> nextOps = EditorOperators(nextKind, IsIndicatorMode);
                string mappedForNext = FilterOperatorCatalog.ToEditorOperator(_operator, nextKind);

                if (nextOps.Contains(mappedForNext, StringComparer.Ordinal))
                {
                    targetOperator = mappedForNext;
                }
                else
                {
                    string mappedForPrev = FilterOperatorCatalog.ToEditorOperator(_operator, previousKind);
                    if (previousOps.Contains(mappedForPrev, StringComparer.Ordinal))
                    {
                        targetOperator = nextOps[0];
                    }
                }
            }

            // Update ItemsSource before Operator so Avalonia ComboBox never sees an operator missing
            // from its active list, and re-notify shared operators (e.g., "==") to restore selection.
            _activeKind = nextKind;
            _activeIsIndicatorMode = IsIndicatorMode;
            OnPropertyChanged(nameof(OperatorsForField));
            OnPropertyChanged(nameof(OperatorHint));

            if (!string.Equals(_operator, targetOperator, StringComparison.Ordinal))
            {
                _operator = targetOperator;
                OnPropertyChanged(nameof(Operator));
                NotifyOperatorDependents();
                DiscardUnusedOperands();
            }
            else if (listChanged)
            {
                OnPropertyChanged(nameof(Operator));
            }

            Revalidate();
        }

        partial void OnSecondaryValueChanged(string? value)
        {
            if (!_isInitializing)
            {
                Revalidate();
            }
        }

        partial void OnValueChanged(string value)
        {
            OnPropertyChanged(nameof(SelectedTargetField));
            if (!_isInitializing)
            {
                Revalidate();
            }
        }

        public FilterRuleViewModel(FilterRule model, IReadOnlyList<ColumnItemViewModel> availableFields, ILocalizationService? localizationService = null)
        {
            _availableFields = availableFields;
            _localizationService = localizationService ?? NullLocalizationService.Instance;
            _isInitializing = true;
            try
            {
                string field = model.Field ?? string.Empty;
                bool isUnary = FilterOperatorCatalog.GetArity(model.Operator) == FilterOperatorArity.Unary;
                string initialMode;
                if (model.IsCompareToField && !isUnary)
                {
                    initialMode = "Indicator";
                }
                else if (FilterRuleValidator.TryGetFieldKind(field, out var knownKind))
                {
                    initialMode = knownKind == FilterFieldKind.Numeric ? "Numeric" : "String";
                }
                else if (string.Equals(model.CompareMode, "String", StringComparison.OrdinalIgnoreCase))
                {
                    initialMode = "String";
                }
                else if (string.Equals(model.CompareMode, "Numeric", StringComparison.OrdinalIgnoreCase))
                {
                    initialMode = "Numeric";
                }
                else if (DefaultTextColumnNames.Contains(field) || IsTextOperatorSpelling(model.Operator))
                {
                    initialMode = "String";
                }
                else
                {
                    initialMode = "Numeric";
                }

                _field = field;
                _value = isUnary ? string.Empty : model.Value ?? string.Empty;
                _secondaryValue = FilterOperatorCatalog.GetArity(model.Operator) == FilterOperatorArity.Range ? model.SecondaryValue : null;
                _compareMode = initialMode;
                _isNumericMode = string.Equals(initialMode, "Numeric", StringComparison.Ordinal);
                _isStringMode = string.Equals(initialMode, "String", StringComparison.Ordinal);
                _isIndicatorMode = string.Equals(initialMode, "Indicator", StringComparison.Ordinal);
                _isCompareToField = _isIndicatorMode;

                FilterFieldKind kind = EffectiveKind();
                _operator = FilterOperatorCatalog.ToEditorOperator(model.Operator, kind);
                _activeKind = kind;
                _activeIsIndicatorMode = _isIndicatorMode;
                Revalidate();
            }
            finally
            {
                _isInitializing = false;
            }
        }

        private void Revalidate()
        {
            FilterRuleProblem? problem = FilterRuleValidator.Validate(ToModel());
            ProblemText = problem == null ? null : DescribeProblem(problem);
        }

        /// <summary>The localized message for a validator problem.</summary>
        internal string DescribeProblem(FilterRuleProblem problem)
        {
            // A problem without a reason is classified from the part of the rule it is about.
            FilterRuleProblemReason reason = problem.Reason ?? problem.Part switch
            {
                FilterRuleProblemPart.Field => FilterRuleProblemReason.UnknownField,
                FilterRuleProblemPart.Operator => FilterRuleProblemReason.OperatorNotValid,
                _ when !IsCompareToField => FilterRuleProblemReason.ValueNotNumber,
                _ when !TickerRow.TryGetFieldType(Value, out _) => FilterRuleProblemReason.TargetFieldUnknown,
                _ => FilterRuleProblemReason.TargetFieldKindMismatch
            };

            return reason switch
            {
                FilterRuleProblemReason.UnknownField => FormatProblem("FilterSettings_Problem_UnknownField", Field),
                FilterRuleProblemReason.OperatorNotValid => FormatProblem("FilterSettings_Problem_OperatorNotValid", Operator, Field),
                FilterRuleProblemReason.ValueNotNumber => FormatProblem("FilterSettings_Problem_ValueNotNumber", Value, Field),
                FilterRuleProblemReason.TargetFieldUnknown => FormatProblem("FilterSettings_Problem_TargetFieldUnknown", Value),
                FilterRuleProblemReason.TargetFieldKindMismatch => FormatProblem("FilterSettings_Problem_TargetFieldKindMismatch", Field, Value),
                FilterRuleProblemReason.EmptyPattern => FormatProblem("FilterSettings_Problem_EmptyPattern", Operator),
                FilterRuleProblemReason.UnaryCompareNotAllowed => FormatProblem("FilterSettings_Problem_UnaryCompareNotAllowed", Operator),
                FilterRuleProblemReason.UnaryValueMustBeEmpty => FormatProblem("FilterSettings_Problem_UnaryValueMustBeEmpty", Operator),
                FilterRuleProblemReason.BetweenCompareNotAllowed => FormatProblem("FilterSettings_Problem_BetweenCompareNotAllowed", Operator),
                FilterRuleProblemReason.BetweenBoundsInvalid => FormatProblem("FilterSettings_Problem_BetweenBoundsInvalid", Operator),
                FilterRuleProblemReason.InCompareNotAllowed => FormatProblem("FilterSettings_Problem_InCompareNotAllowed", Operator),
                FilterRuleProblemReason.InListEmpty => FormatProblem("FilterSettings_Problem_InListEmpty", Operator),
                FilterRuleProblemReason.NullRule => FormatProblem("FilterSettings_Problem_NullRule"),
                FilterRuleProblemReason.InvalidAncestry => FormatProblem("FilterSettings_Problem_InvalidAncestry"),
                _ => problem.Message
            };
        }

        private string FormatProblem(string key, params object?[] args)
        {
            string template = _localizationService.GetString(key);
            return args.Length == 0 ? template : string.Format(CultureInfo.CurrentUICulture, template, args);
        }

        private static bool IsTextOperatorSpelling(string? op)
        {
            string mapped = FilterOperatorCatalog.ToEditorOperator(op, FilterFieldKind.Tag);
            return mapped == "*=" || mapped == "!*=";
        }

        [RelayCommand]
        private void SelectField(ColumnItemViewModel? field)
        {
            if (field != null)
            {
                SelectedField = field;
            }
        }

        [RelayCommand]
        private void SelectTargetField(ColumnItemViewModel? field)
        {
            if (field != null)
            {
                SelectedTargetField = field;
            }
        }

        [RelayCommand]
        private void SetModeNumeric()
        {
            if (!CanSetNumericMode)
            {
                return;
            }

            _isModeSetByUser = true;
            CompareMode = "Numeric";
        }

        [RelayCommand]
        private void SetModeString()
        {
            if (!CanSetStringMode)
            {
                return;
            }

            _isModeSetByUser = true;
            CompareMode = "String";
        }

        [RelayCommand]
        private void SetModeIndicator()
        {
            if (!CanSetIndicatorMode)
            {
                return;
            }

            _isModeSetByUser = true;
            CompareMode = "Indicator";
            if (SelectedTargetField == null)
            {
                FilterFieldKind leftKind = ResolveFieldKind(Field);
                ColumnItemViewModel? defaultField = leftKind == FilterFieldKind.Tag
                    ? _availableFields.FirstOrDefault(f => f.MemberName != Field)
                    : _availableFields.FirstOrDefault(f => f.MemberName != Field && ResolveFieldKind(f.MemberName) == leftKind)
                      ?? _availableFields.FirstOrDefault(f => f.MemberName != Field);
                defaultField ??= _availableFields.FirstOrDefault();
                if (defaultField != null)
                {
                    Value = defaultField.MemberName;
                }
            }
        }

        [RelayCommand]
        private void SetCompareToField(bool isCompareToField)
        {
            if (isCompareToField)
                SetModeIndicator();
            else if (CanSetNumericMode)
                SetModeNumeric();
            else
                SetModeString();
        }

        public FilterRule ToModel()
        {
            bool isUnary = IsUnaryOperator;
            return new FilterRule
            {
                Field = Field,
                Operator = FilterOperatorCatalog.ToEditorOperator(Operator, EffectiveKind()),
                Value = isUnary ? string.Empty : Value,
                SecondaryValue = IsRangeOperator ? SecondaryValue : null,
                IsCompareToField = !isUnary && IsIndicatorMode,
                CompareMode = CompareMode
            };
        }
    }
}
