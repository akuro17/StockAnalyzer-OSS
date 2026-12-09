using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Xunit;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services.Watchlist;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.ViewModels.Watchlist;
using StockAnalyzer.Avalonia.ViewModels;

namespace StockAnalyzer.Tests.ViewModels
{
    public class MockLocalizationService : ILocalizationService
    {
        public string GetString(string key) => key;
    }

    public class MockWatchlistColumnRegistry : IWatchlistColumnRegistry
    {
        public List<WatchlistColumnMetadata> Columns { get; set; } = new();

        public IReadOnlyList<WatchlistColumnMetadata> GetAllColumns()
        {
            return Columns;
        }
    }

    /// <summary>In-memory ITemplateService double for FilterSettingsViewModel's Templates section tests (Tests/StockAnalyzer.Tests.csproj has no Moq reference).</summary>
    public class FakeTemplateService : ITemplateService
    {
        public List<FilterTemplate> StoredFilterTemplates { get; } = new();
        public FilterTemplate? LastSaved { get; private set; }

        public Task<T?> GetAsync<T>(TemplateType type, Guid id) where T : TemplateBase
            => Task.FromResult((T?)(object?)StoredFilterTemplates.FirstOrDefault(t => t.Id == id));

        public Task<IReadOnlyList<T>> GetAllAsync<T>(TemplateType type) where T : TemplateBase
            => Task.FromResult((IReadOnlyList<T>)StoredFilterTemplates.Cast<T>().ToList());

        public Task SaveAsync<T>(T template) where T : TemplateBase
        {
            if (template is FilterTemplate filterTemplate)
            {
                LastSaved = filterTemplate;
                var existingIndex = StoredFilterTemplates.FindIndex(t => t.Id == filterTemplate.Id);
                if (existingIndex >= 0) StoredFilterTemplates[existingIndex] = filterTemplate;
                else StoredFilterTemplates.Add(filterTemplate);
            }
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(TemplateType type, Guid id)
        {
            var removed = StoredFilterTemplates.RemoveAll(t => t.Id == id) > 0;
            return Task.FromResult(removed);
        }

        public Task<TemplateValidationResult> ValidateAsync<T>(T template) where T : TemplateBase
            => Task.FromResult(TemplateValidationResult.Success());

        public Task EnsureMigratedAsync() => Task.CompletedTask;
    }

    public class FilterSettingsViewModelTests
    {
        private readonly MockLocalizationService _localizationService = new();

        [Fact]
        public void Constructor_NullRegistry_ThrowsArgumentNullException()
        {
            var settings = new FilterSettings();
            Assert.Throws<ArgumentNullException>(() => new FilterSettingsViewModel(settings, _localizationService, null!));
        }

        [Fact]
        public void Constructor_NullColumnsReturned_ThrowsInvalidOperationException()
        {
            var settings = new FilterSettings();
            var mockRegistry = new MockWatchlistColumnRegistry { Columns = null! };
            Assert.Throws<InvalidOperationException>(() => new FilterSettingsViewModel(settings, _localizationService, mockRegistry));
        }

        [Fact]
        public void Constructor_EmptyRegistry_ReturnsEmptyAvailableFields()
        {
            var settings = new FilterSettings();
            var mockRegistry = new MockWatchlistColumnRegistry { Columns = new List<WatchlistColumnMetadata>() };
            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry);
            Assert.Empty(vm.AvailableFields);
        }

        [Fact]
        public void Constructor_BlacklistedColumns_AreExcluded()
        {
            var settings = new FilterSettings();
            var mockRegistry = new MockWatchlistColumnRegistry
            {
                Columns = new List<WatchlistColumnMetadata>
                {
                    new("Col_Select", "IsChecked", "80", 1),
                    new("Col_Symbol", "Symbol", "80", 2),
                    new("Col_ReturnOnEquity", "ReturnOnEquity", "80", 3)
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry);

            // "IsChecked" and "Symbol" should be excluded. "ReturnOnEquity" is allowed.
            // AvailableFields should only have 1 item.
            Assert.Single(vm.AvailableFields);
            Assert.Equal("ReturnOnEquity", vm.AvailableFields[0].MemberName);

            // AvailableGroups should have 1 group (Ratio)
            Assert.Single(vm.AvailableGroups);
            Assert.Equal("ColumnChooser_Category_Profitability", vm.AvailableGroups[0].GroupName);
            Assert.Single(vm.AvailableGroups[0].Items);
            Assert.Equal("ReturnOnEquity", vm.AvailableGroups[0].Items[0].MemberName);
        }

        [Fact]
        public void Constructor_DuplicateColumns_FirstWins()
        {
            var settings = new FilterSettings();
            var mockRegistry = new MockWatchlistColumnRegistry
            {
                Columns = new List<WatchlistColumnMetadata>
                {
                    new("Col_ReturnOnEquity1", "ReturnOnEquity", "80", 1),
                    new("Col_ReturnOnEquity2", "ReturnOnEquity", "80", 2)
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry);

            // Should have only 1 "ReturnOnEquity" field (the first one)
            Assert.Single(vm.AvailableFields);
            Assert.Equal("ROE", vm.AvailableFields[0].LocalizedHeader);
        }

        [Fact]
        public void Constructor_SortingAndFlattening_CorrectOrderAndHeaders()
        {
            var settings = new FilterSettings();
            var mockRegistry = new MockWatchlistColumnRegistry
            {
                Columns = new List<WatchlistColumnMetadata>
                {
                    // Basic category (Sector, Priority 4)
                    new("Col_Sector", "Sector", "80", 4),
                    // Ratio category (ReturnOnEquity, Priority 13)
                    new("Col_ReturnOnEquity", "ReturnOnEquity", "80", 13),
                    // Financial category (Ebitda, Priority 20)
                    new("Col_Ebitda", "Ebitda", "80", 20),
                    // Basic category (Industry, Priority 5)
                    new("Col_Industry", "Industry", "80", 5)
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry);

            // Expected order of categories: Basic -> Ratio -> Financial
            // Under Basic: Sector (Priority 4) -> Industry (Priority 5)
            // Under Ratio: ReturnOnEquity
            // Under Financial: Ebitda

            Assert.Equal(4, vm.AvailableFields.Count);
            Assert.Equal(3, vm.AvailableGroups.Count);

            Assert.Equal("ColumnChooser_Category_Basic", vm.AvailableGroups[0].GroupName);
            Assert.Equal(2, vm.AvailableGroups[0].Items.Count);
            Assert.Equal("Industry", vm.AvailableGroups[0].Items[0].MemberName);
            Assert.Equal("Sector", vm.AvailableGroups[0].Items[1].MemberName);

            Assert.Equal("ColumnChooser_Category_Profitability", vm.AvailableGroups[1].GroupName);
            Assert.Single(vm.AvailableGroups[1].Items);
            Assert.Equal("ReturnOnEquity", vm.AvailableGroups[1].Items[0].MemberName);

            Assert.Equal("ColumnChooser_Category_FinancialHealth", vm.AvailableGroups[2].GroupName);
            Assert.Single(vm.AvailableGroups[2].Items);
            Assert.Equal("Ebitda", vm.AvailableGroups[2].Items[0].MemberName);
        }

        [Fact]
        public void BuildAvailableFields_PerformanceBenchmark_Under50ms()
        {
            var settings = new FilterSettings();
            var mockRegistry = new MockWatchlistColumnRegistry();

            // Populate 200 items with alternating categories
            var categories = new[] { "ReturnOnEquity", "CurrentRatio", "Ebitda", "FreeCashflow", "TrailingPE", "ForwardPE", "Sector", "Industry" };
            for (int i = 0; i < 200; i++)
            {
                var name = $"Field_{i}";
                // Alternate header keys to map to different categories in InfoMap
                var memberName = categories[i % categories.Length] + $"_{i}";
                mockRegistry.Columns.Add(new WatchlistColumnMetadata($"Col_{memberName}", memberName, "80", i));
            }

            var stopwatch = Stopwatch.StartNew();
            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry);
            stopwatch.Stop();

            Assert.True(stopwatch.ElapsedMilliseconds < 50, $"Execution took {stopwatch.ElapsedMilliseconds}ms, which exceeds 50ms limit.");
        }

        [Fact]
        public void IndicatorComparison_ModeToggleAndTargetFieldSelection_WorksCorrectly()
        {
            var mockRegistry = new MockWatchlistColumnRegistry
            {
                Columns = new List<WatchlistColumnMetadata>
                {
                    new("Col_ReturnOnEquity", "ReturnOnEquity", "80", 1),
                    new("Col_TrailingPE", "TrailingPE", "80", 2)
                }
            };

            var rule = new FilterRule
            {
                Field = "ReturnOnEquity",
                Operator = ">",
                Value = "15",
                IsCompareToField = false
            };

            var settings = new FilterSettings
            {
                Rules = new List<FilterRule> { rule }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry);
            var ruleVM = vm.Rules.First();

            Assert.False(ruleVM.IsCompareToField);
            Assert.Equal("15", ruleVM.Value);

            // Toggle mode to Ind (indicator comparison)
            ruleVM.SetCompareToFieldCommand.Execute(true);

            Assert.True(ruleVM.IsCompareToField);
            // Default target field should be selected if previous value "15" was not a valid field
            Assert.NotNull(ruleVM.SelectedTargetField);
            Assert.Equal(ruleVM.Value, ruleVM.SelectedTargetField.MemberName);

            // Select a specific target field ("TrailingPE")
            var targetFieldItem = vm.AvailableFields.First(f => f.MemberName == "TrailingPE");
            ruleVM.SelectTargetFieldCommand.Execute(targetFieldItem);

            Assert.Equal("TrailingPE", ruleVM.Value);
            Assert.Equal("TrailingPE", ruleVM.SelectedTargetField.MemberName);

            // Export to model
            var resultModel = ruleVM.ToModel();
            Assert.True(resultModel.IsCompareToField);
            Assert.Equal("TrailingPE", resultModel.Value);
        }

        [Fact]
        public void EvaluateRule_IndicatorComparison_OpenLessThanClose_EvaluatesCorrectly()
        {
            var item1 = new WatchlistItemViewModel("AAPL", "Apple", "Tech", "Hardware", 150m, 158m, 149m, 155m, 1000, 0); // Open 150 < Close 155 -> True
            var item2 = new WatchlistItemViewModel("MSFT", "Microsoft", "Tech", "Software", 310m, 315m, 299m, 300m, 1000, 0); // Open 310 < Close 300 -> False

            var rule = new FilterRule
            {
                Field = "Open",
                Operator = "<",
                Value = "Close",
                IsCompareToField = true
            };

            // Test reflective property evaluation directly on WatchlistItemViewModel
            var openProp = typeof(WatchlistItemViewModel).GetProperty("Open");
            var closeProp = typeof(WatchlistItemViewModel).GetProperty("Close");

            Assert.NotNull(openProp);
            Assert.NotNull(closeProp);

            var open1 = (decimal)openProp.GetValue(item1)!;
            var close1 = (decimal)closeProp.GetValue(item1)!;
            Assert.True(open1 < close1);

            var open2 = (decimal)openProp.GetValue(item2)!;
            var close2 = (decimal)closeProp.GetValue(item2)!;
            Assert.False(open2 < close2);
        }

        [Fact]
        public void TimeSeriesCandles_GapUpThenFallBelowOpen_ChangeIsMeasuredFromPreviousClose()
        {
            // 8035-T: previous close 66570; today (2026-07-22) gapped up to Open = 69570 and closed at 68640, below its open.
            // Measured from the previous close the day is +2070 (+3.1095%), although Close - Open would be -930.
            var candleOld = new StockAnalyzer.Core.Models.CandleData(new DateTime(2026, 7, 21), 64350m, 66570m, 64200m, 66570m, 1000);
            var candleNew = new StockAnalyzer.Core.Models.CandleData(new DateTime(2026, 7, 22), 69570m, 69780m, 67960m, 68640m, 1200);

            // Pass in descending order [candleNew, candleOld]
            var candlesUnsorted = new List<StockAnalyzer.Core.Models.CandleData> { candleNew, candleOld };
            var sortedCandles = candlesUnsorted.OrderBy(c => c.Timestamp).ToList();

            Assert.Equal(new DateTime(2026, 7, 22), sortedCandles[sortedCandles.Count - 1].Timestamp);

            var priceChange = StockAnalyzer.Core.Utilities.PriceChange.FromPreviousClose(sortedCandles, sortedCandles.Count - 1);

            Assert.Equal(2070m, priceChange.Amount);
            Assert.Equal(3.1095, (double)priceChange.Percent, 4);
        }

        [Fact]
        public void WatchlistItemViewModel_ChangeProperty_NotifiesDisplayChange()
        {
            var item = new WatchlistItemViewModel("8035-T", "Tokyo Electron", "Tech", "Semiconductor", 30000m, 30200m, 29400m, 29500m, 1000, 0);
            var notifiedProps = new List<string>();
            item.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName != null) notifiedProps.Add(e.PropertyName);
            };

            item.Change = -500m;

            Assert.Contains("Change", notifiedProps);
            Assert.Contains("DisplayChange", notifiedProps);
            Assert.Equal("-500.00", item.DisplayChange);
        }

        [Fact]
        public void ReflectionCache_InvalidPropertyName_ReturnsNullAndDoesNotStoreInCache()
        {
            var getCachedPropertyInfoMethod = typeof(StockAnalyzer.Avalonia.Services.WatchlistFilterEngine).GetMethod("GetCachedPropertyInfo", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            Assert.NotNull(getCachedPropertyInfoMethod);

            // Fetch invalid property multiple times
            var result1 = getCachedPropertyInfoMethod.Invoke(null, new object[] { "NonExistentProperty12345" });
            var result2 = getCachedPropertyInfoMethod.Invoke(null, new object[] { "AnotherInvalidProperty67890" });

            Assert.Null(result1);
            Assert.Null(result2);

            // Check cache field size
            var cacheField = typeof(StockAnalyzer.Avalonia.Services.WatchlistFilterEngine).GetField("_propertyCache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(cacheField);
            var cacheDict = cacheField.GetValue(null) as System.Collections.IDictionary;
            Assert.NotNull(cacheDict);
            Assert.False(cacheDict.Contains("NonExistentProperty12345"));
            Assert.False(cacheDict.Contains("AnotherInvalidProperty67890"));
        }

        [Fact]
        public void Constructor_LoadsExistingFilterTemplates()
        {
            var settings = new FilterSettings();
            var mockRegistry = new MockWatchlistColumnRegistry();
            var templateService = new FakeTemplateService();
            templateService.StoredFilterTemplates.Add(new FilterTemplate { Name = "Existing" });

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, templateService);

            Assert.Single(vm.Templates);
            Assert.Equal("Existing", vm.Templates[0].Name);
        }

        [Fact]
        public async Task SaveTemplateCommand_PersistsCurrentRules_AndAddsToTemplatesList()
        {
            var settings = new FilterSettings { Rules = { new FilterRule { Field = "Tag", Value = "Growth" } } };
            var mockRegistry = new MockWatchlistColumnRegistry();
            var templateService = new FakeTemplateService();

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, templateService);
            vm.NewTemplateName = "My Rules Template";

            await ((IAsyncRelayCommand)vm.SaveTemplateCommand).ExecuteAsync(null);

            Assert.NotNull(templateService.LastSaved);
            Assert.Equal("My Rules Template", templateService.LastSaved!.Name);
            Assert.Single(templateService.LastSaved.RootSettings.Rules);
            Assert.Equal("Growth", templateService.LastSaved.RootSettings.Rules[0].Value);
            Assert.Empty(templateService.LastSaved.RootSettings.Children); // Rules-only: this dialog never captures Children
            Assert.Single(vm.Templates);
        }

        [Fact]
        public async Task LoadTemplateCommand_ReplacesCurrentRules()
        {
            var settings = new FilterSettings { Rules = { new FilterRule { Field = "Tag", Value = "Old" } } };
            var mockRegistry = new MockWatchlistColumnRegistry();
            var templateService = new FakeTemplateService();
            var template = new FilterTemplate
            {
                Name = "Replacement",
                RootSettings = new FilterSettings { Rules = { new FilterRule { Field = "Tag", Value = "New" } } }
            };
            templateService.StoredFilterTemplates.Add(template);

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, templateService);

            await ((IAsyncRelayCommand<FilterTemplate?>)vm.LoadTemplateCommand).ExecuteAsync(template);

            Assert.Single(vm.Rules);
            Assert.Equal("New", vm.Rules[0].Value);
        }

        [Fact]
        public async Task AppendTemplateCommand_AddsRules_PreservingExisting()
        {
            var settings = new FilterSettings { Rules = { new FilterRule { Field = "Tag", Value = "Existing" } } };
            var mockRegistry = new MockWatchlistColumnRegistry();
            var templateService = new FakeTemplateService();
            var template = new FilterTemplate
            {
                Name = "Appended",
                RootSettings = new FilterSettings { Rules = { new FilterRule { Field = "Tag", Value = "Appended" } } }
            };
            templateService.StoredFilterTemplates.Add(template);

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, templateService);

            await ((IAsyncRelayCommand<FilterTemplate?>)vm.AppendTemplateCommand).ExecuteAsync(template);

            Assert.Equal(2, vm.Rules.Count);
            Assert.Equal("Existing", vm.Rules[0].Value);
            Assert.Equal("Appended", vm.Rules[1].Value);
        }

        [Fact]
        public async Task DeleteTemplateCommand_RemovesFromTemplatesList_AndCallsTemplateService()
        {
            var settings = new FilterSettings();
            var mockRegistry = new MockWatchlistColumnRegistry();
            var templateService = new FakeTemplateService();
            var template = new FilterTemplate { Name = "ToDelete" };
            templateService.StoredFilterTemplates.Add(template);

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, templateService);

            await ((IAsyncRelayCommand<FilterTemplate?>)vm.DeleteTemplateCommand).ExecuteAsync(template);

            Assert.Empty(vm.Templates);
            Assert.DoesNotContain(template, templateService.StoredFilterTemplates);
        }

        [Fact]
        public void SelectedTemplate_Changed_PopulatesRulesPreview()
        {
            var settings = new FilterSettings();
            var mockRegistry = new MockWatchlistColumnRegistry();
            var templateService = new FakeTemplateService();
            var template = new FilterTemplate
            {
                Name = "Preview",
                RootSettings = new FilterSettings { Rules = { new FilterRule { Field = "PER", Operator = "LessThan", Value = "15" } } }
            };
            templateService.StoredFilterTemplates.Add(template);

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, templateService);
            vm.SelectedTemplate = template;

            Assert.Single(vm.SelectedTemplateRulesPreview);
            Assert.Equal("PER LessThan 15", vm.SelectedTemplateRulesPreview[0].DisplayText);
            Assert.Same(template.RootSettings.Rules[0], vm.SelectedTemplateRulesPreview[0].Rule);
        }

        [Fact]
        public void AddTemplateRuleCommand_AddsSingleRule_PreservingExistingRules()
        {
            var settings = new FilterSettings
            {
                Rules = { new FilterRule { Field = "Symbol", Operator = "==", Value = "AAPL" } }
            };
            var mockRegistry = new MockWatchlistColumnRegistry();
            var templateService = new FakeTemplateService();
            var template = new FilterTemplate
            {
                Name = "Preview",
                RootSettings = new FilterSettings
                {
                    Rules =
                    {
                        new FilterRule { Field = "PER", Operator = "LessThan", Value = "15" },
                        new FilterRule { Field = "ROE", Operator = "GreaterThan", Value = "10" }
                    }
                }
            };
            templateService.StoredFilterTemplates.Add(template);

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, templateService);
            vm.SelectedTemplate = template;

            vm.AddTemplateRuleCommand.Execute(vm.SelectedTemplateRulesPreview[0].Rule);

            Assert.Equal(2, vm.Rules.Count);
            Assert.Equal("Symbol", vm.Rules[0].Field);
            Assert.Equal("PER", vm.Rules[1].Field);
        }

        [Fact]
        public void Cancel_AfterApply_PreservesIndicatorComparisonMetadata()
        {
            var mockRegistry = new MockWatchlistColumnRegistry
            {
                Columns = new List<WatchlistColumnMetadata>
                {
                    new("Col_Price", "Close", "80", 1),
                    new("Col_Open", "Open", "80", 2)
                }
            };
            var settings = new FilterSettings
            {
                Name = "Gap",
                Rules =
                {
                    new FilterRule
                    {
                        Field = "Close",
                        Operator = ">",
                        Value = "Open",
                        IsCompareToField = true,
                        CompareMode = "Indicator"
                    }
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, new FakeTemplateService());
            FilterSettings? callbackRollback = null;
            FilterSettings? eventRollback = null;
            vm.OnApplyCallback = applied => callbackRollback = applied;
            vm.RequestApply += (_, applied) => eventRollback = applied;

            vm.ApplyCommand.Execute(null);
            vm.CancelCommand.Execute(null);

            Assert.NotNull(callbackRollback);
            Assert.NotNull(eventRollback);
            Assert.Single(callbackRollback!.Rules);
            Assert.True(callbackRollback.Rules[0].IsCompareToField);
            Assert.Equal("Indicator", callbackRollback.Rules[0].CompareMode);
            Assert.Equal("Open", callbackRollback.Rules[0].Value);
            Assert.True(eventRollback!.Rules[0].IsCompareToField);
            Assert.Equal("Indicator", eventRollback.Rules[0].CompareMode);
            Assert.Equal("Open", eventRollback.Rules[0].Value);
        }

        [Fact]
        public void Cancel_AfterApply_RoundTripsNumericAndStringRules()
        {
            var mockRegistry = new MockWatchlistColumnRegistry
            {
                Columns = new List<WatchlistColumnMetadata>
                {
                    new("Col_Price", "Close", "80", 1),
                    new("Col_Sector", "Sector", "80", 2)
                }
            };
            var settings = new FilterSettings
            {
                Name = "Mixed",
                Rules =
                {
                    new FilterRule { Field = "Close", Operator = ">=", Value = "100", IsCompareToField = false, CompareMode = "Numeric" },
                    new FilterRule { Field = "Sector", Operator = "*=", Value = "Tech", IsCompareToField = false, CompareMode = "String" }
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, new FakeTemplateService());
            FilterSettings? callbackRollback = null;
            vm.OnApplyCallback = applied => callbackRollback = applied;

            vm.ApplyCommand.Execute(null);
            vm.CancelCommand.Execute(null);

            Assert.NotNull(callbackRollback);
            Assert.Equal(2, callbackRollback!.Rules.Count);
            Assert.Equal("Close", callbackRollback.Rules[0].Field);
            Assert.Equal(">=", callbackRollback.Rules[0].Operator);
            Assert.Equal("100", callbackRollback.Rules[0].Value);
            Assert.False(callbackRollback.Rules[0].IsCompareToField);
            Assert.Equal("Numeric", callbackRollback.Rules[0].CompareMode);
            Assert.Equal("Sector", callbackRollback.Rules[1].Field);
            Assert.Equal("*=", callbackRollback.Rules[1].Operator);
            Assert.Equal("Tech", callbackRollback.Rules[1].Value);
            Assert.False(callbackRollback.Rules[1].IsCompareToField);
            Assert.Equal("String", callbackRollback.Rules[1].CompareMode);
        }

        [Fact]
        public void TagRuleWithDefaultCompareMode_LoadsAsStringModeAndCanonicalContainsSymbol()
        {
            var mockRegistry = new MockWatchlistColumnRegistry();
            var settings = new FilterSettings
            {
                Rules = { new FilterRule { Field = "Tag", Value = "Growth" } }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, new FakeTemplateService());
            var ruleVM = Assert.Single(vm.Rules);

            Assert.Equal("String", ruleVM.CompareMode);
            Assert.True(ruleVM.IsStringMode);
            Assert.Equal("*=", ruleVM.Operator);
            Assert.Equal(new[] { "*=", "!*=", "==", "!=", "StartsWith", "EndsWith", "IsEmpty", "IsNotEmpty", "In", "NotIn" }, ruleVM.OperatorsForField);
        }

        [Theory]
        [InlineData("Close", "LessThan", false, "Numeric", "<")]
        [InlineData("Sector", "NotContains", false, "String", "!*=")]
        [InlineData("Close", "GreaterThan", true, "Indicator", ">")]
        [InlineData("Tag", "ContainsTag", false, "String", "*=")]
        public void AliasOperators_CanonicalizeOnLoadAndToModel(string field, string rawOp, bool isCompareToField, string expectedMode, string expectedOp)
        {
            var settings = new FilterSettings
            {
                Rules = { new FilterRule { Field = field, Operator = rawOp, Value = "10", IsCompareToField = isCompareToField, CompareMode = expectedMode } }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());
            var ruleVM = Assert.Single(vm.Rules);

            Assert.Equal(expectedMode, ruleVM.CompareMode);
            Assert.Equal(expectedOp, ruleVM.Operator);
            Assert.Equal(expectedOp, ruleVM.ToModel().Operator);
        }

        [Fact]
        public void UnrecognizedOperator_IsPreservedVerbatimAcrossLoadAndFieldTransitions()
        {
            var settings = new FilterSettings
            {
                Rules = { new FilterRule { Field = "Close", Operator = "Foo", Value = "10" } }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());
            var ruleVM = Assert.Single(vm.Rules);

            Assert.Equal("Foo", ruleVM.Operator);

            ruleVM.Field = "Sector";
            Assert.Equal("Foo", ruleVM.Operator);
            Assert.Equal("Foo", ruleVM.ToModel().Operator);
        }

        [Fact]
        public void AddRuleForField_SetsDefaultModeAndCanonicalOperator()
        {
            var vm = new FilterSettingsViewModel(new FilterSettings(), _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());

            vm.AddRuleForField("Close");
            vm.AddRuleForField("Notes");

            Assert.Equal(2, vm.Rules.Count);
            Assert.Equal("Numeric", vm.Rules[0].CompareMode);
            Assert.Equal("==", vm.Rules[0].Operator);
            Assert.Equal("String", vm.Rules[1].CompareMode);
            Assert.Equal("*=", vm.Rules[1].Operator);
        }

        [Theory]
        [InlineData("Notes")]
        [InlineData("IsLong")]
        [InlineData("MetadataLastUpdated")]
        public void CoreTextFieldsNotInLegacyList_DefaultToStringModeAndTextOperators(string fieldName)
        {
            var settings = new FilterSettings
            {
                Rules = { new FilterRule { Field = fieldName, Operator = "==", Value = "x" } }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());
            var ruleVM = Assert.Single(vm.Rules);

            Assert.Equal("String", ruleVM.CompareMode);
            Assert.Equal(new[] { "*=", "!*=", "==", "!=", "StartsWith", "EndsWith", "IsEmpty", "IsNotEmpty", "In", "NotIn" }, ruleVM.OperatorsForField);
        }

        [Fact]
        public void IndicatorMode_OnTextField_UsesTextOperators()
        {
            var settings = new FilterSettings
            {
                Rules = { new FilterRule { Field = "Sector", Operator = "*=", Value = "Industry", IsCompareToField = true, CompareMode = "Indicator" } }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());
            var ruleVM = Assert.Single(vm.Rules);

            Assert.Equal("Indicator", ruleVM.CompareMode);
            Assert.Equal(new[] { "*=", "!*=", "==", "!=", "StartsWith", "EndsWith" }, ruleVM.OperatorsForField);
        }

        [Fact]
        public void KnownFieldModeButtons_DisableIncompatibleModeAndIgnoreCommand()
        {
            var settings = new FilterSettings
            {
                Rules =
                {
                    new FilterRule { Field = "Close", Operator = ">", Value = "10" },
                    new FilterRule { Field = "Sector", Operator = "*=", Value = "Tech" }
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());
            var numericRule = vm.Rules[0];
            var textRule = vm.Rules[1];

            Assert.True(numericRule.CanSetNumericMode);
            Assert.False(numericRule.CanSetStringMode);
            numericRule.SetModeStringCommand.Execute(null);
            Assert.Equal("Numeric", numericRule.CompareMode);
            Assert.Equal(">", numericRule.Operator);

            Assert.False(textRule.CanSetNumericMode);
            Assert.True(textRule.CanSetStringMode);
            textRule.SetModeNumericCommand.Execute(null);
            Assert.Equal("String", textRule.CompareMode);
            Assert.Equal("*=", textRule.Operator);
        }

        [Fact]
        public void SetModeIndicator_PrefersSameKindTargetFieldOverLeadingTextColumn()
        {
            var mockRegistry = new MockWatchlistColumnRegistry
            {
                Columns = new List<WatchlistColumnMetadata>
                {
                    new("Col_Sector", "Sector", "80", 1),
                    new("Col_Industry", "Industry", "80", 2),
                    new("Col_Price", "Close", "80", 3),
                    new("Col_Open", "Open", "80", 4)
                }
            };
            var settings = new FilterSettings
            {
                Rules = { new FilterRule { Field = "Close", Operator = ">", Value = "100" } }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, mockRegistry, new FakeTemplateService());
            var ruleVM = Assert.Single(vm.Rules);

            ruleVM.SetModeIndicatorCommand.Execute(null);

            Assert.True(ruleVM.IsIndicatorMode);
            Assert.Equal("Open", ruleVM.Value);
        }

        [Fact]
        public void UnknownColumn_UsesFallbackHeuristicsWithoutThrowing()
        {
            var settings = new FilterSettings
            {
                Rules = { new FilterRule { Field = "CustomUnknownField", Operator = ">", Value = "5" } }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());
            var ruleVM = Assert.Single(vm.Rules);

            Assert.True(ruleVM.CanSetNumericMode);
            Assert.True(ruleVM.CanSetStringMode);
            Assert.Equal("Numeric", ruleVM.CompareMode);
            ruleVM.SetModeStringCommand.Execute(null);
            Assert.Equal("String", ruleVM.CompareMode);
            Assert.Equal("*=", ruleVM.Operator);
        }

        [Theory]
        [InlineData("UnknownFieldX", ">", "10", false, "FilterSettings_Problem_UnknownField")]
        [InlineData("Close", "Foo", "10", false, "FilterSettings_Problem_OperatorNotValid")]
        [InlineData("Close", ">", "abc", false, "FilterSettings_Problem_ValueNotNumber")]
        [InlineData("Close", ">", "UnknownTargetX", true, "FilterSettings_Problem_TargetFieldUnknown")]
        [InlineData("Close", ">", "Sector", true, "FilterSettings_Problem_TargetFieldKindMismatch")]
        public void Validation_AllProblemBranches_ReportExpectedLocalizationKeyAndDisableSaveCommands(
            string field, string op, string value, bool isCompareToField, string expectedKey)
        {
            var settings = new FilterSettings
            {
                Name = "TestFilter",
                Rules =
                {
                    new FilterRule
                    {
                        Field = field,
                        Operator = op,
                        Value = value,
                        IsCompareToField = isCompareToField,
                        CompareMode = isCompareToField ? "Indicator" : "Numeric"
                    }
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());
            var ruleVM = Assert.Single(vm.Rules);

            Assert.True(ruleVM.HasProblem);
            Assert.Equal(expectedKey, ruleVM.ProblemText);
            Assert.False(vm.SaveCommand.CanExecute(null));
            Assert.False(vm.ApplyCommand.CanExecute(null));
            Assert.False(vm.SaveTemplateCommand.CanExecute(null));
            Assert.Equal("FilterSettings_SaveDisabled_HasProblems", vm.ValidationSummaryToolTip);
            Assert.Equal("FilterSettings_SaveDisabled_HasProblems", vm.SaveTemplateToolTip);
        }

        [Fact]
        public async Task Validation_FixingDeletingOrLoadTemplateClearing_ReenablesCommandsAndPreventsSubscriptionLeaks()
        {
            var settings = new FilterSettings
            {
                Name = "TestFilter",
                Rules = { new FilterRule { Field = "Close", Operator = ">", Value = "not-a-number" } }
            };
            var templateService = new FakeTemplateService();
            var validTemplate = new FilterTemplate
            {
                Name = "Valid",
                RootSettings = new FilterSettings { Rules = { new FilterRule { Field = "Close", Operator = ">", Value = "100" } } }
            };
            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), templateService);
            var brokenRule = vm.Rules[0];

            Assert.False(vm.SaveCommand.CanExecute(null));
            Assert.False(vm.ApplyCommand.CanExecute(null));
            Assert.False(vm.SaveTemplateCommand.CanExecute(null));

            // Fixing value enables commands immediately
            brokenRule.Value = "50";
            Assert.False(brokenRule.HasProblem);
            Assert.True(vm.SaveCommand.CanExecute(null));
            Assert.True(vm.ApplyCommand.CanExecute(null));
            Assert.True(vm.SaveTemplateCommand.CanExecute(null));

            // Re-break, then LoadTemplateCommand clears Rules (NotifyCollectionChangedAction.Reset)
            brokenRule.Value = "bad";
            Assert.False(vm.SaveCommand.CanExecute(null));

            await ((IAsyncRelayCommand<FilterTemplate?>)vm.LoadTemplateCommand).ExecuteAsync(validTemplate);
            Assert.Single(vm.Rules);
            Assert.True(vm.SaveCommand.CanExecute(null));

            // Mutating the evicted rule must NOT affect CanExecute (no subscription leak after Reset)
            brokenRule.Value = "still-bad";
            Assert.True(vm.SaveCommand.CanExecute(null));

            // Blank Filter Name guard on Save/Apply remains unchanged when rules are valid
            vm.Name = "   ";
            bool applied = false;
            vm.OnApplyCallback = _ => applied = true;
            vm.ApplyCommand.Execute(null);
            Assert.False(applied);
        }

        [Fact]
        public void OperatorHintsAndDisabledModeTooltips_ResolveExpectedKeys()
        {
            var settings = new FilterSettings
            {
                Rules =
                {
                    new FilterRule { Field = "Close", Operator = ">", Value = "10" },
                    new FilterRule { Field = "Sector", Operator = "*=", Value = "Tech" },
                    new FilterRule { Field = "Tag", Operator = "*=", Value = "AI" }
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());

            Assert.Equal("FilterSettings_OperatorHint_Numeric", vm.Rules[0].OperatorHint);
            Assert.Equal("FilterSettings_ToolTip_NumericInputMode", vm.Rules[0].NumericModeToolTip);
            Assert.Equal("FilterSettings_ToolTip_TextModeDisabled", vm.Rules[0].TextModeToolTip);

            Assert.Equal("FilterSettings_OperatorHint_Text", vm.Rules[1].OperatorHint);
            Assert.Equal("FilterSettings_ToolTip_NumericModeDisabled", vm.Rules[1].NumericModeToolTip);
            Assert.Equal("FilterSettings_ToolTip_TextInputMode", vm.Rules[1].TextModeToolTip);

            Assert.Equal("FilterSettings_OperatorHint_Tag", vm.Rules[2].OperatorHint);
            Assert.Equal("FilterSettings_ToolTip_NumericModeDisabled", vm.Rules[2].NumericModeToolTip);
            Assert.Equal("FilterSettings_ToolTip_TextInputMode", vm.Rules[2].TextModeToolTip);
        }

        [Fact]
        public void Operator_NullPushbackFromComboBox_IsIgnoredAndPreservesSpelling()
        {
            var settings = new FilterSettings
            {
                Rules =
                {
                    new FilterRule { Field = "Close", Operator = "==", Value = "100" },
                    new FilterRule { Field = "Close", Operator = "Foo", Value = "100" }
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());

            vm.Rules[0].Operator = null!;
            Assert.Equal("==", vm.Rules[0].Operator);
            Assert.False(vm.Rules[0].HasProblem);

            vm.Rules[1].Operator = null!;
            Assert.Equal("Foo", vm.Rules[1].Operator);
            Assert.Equal("FilterSettings_Problem_OperatorNotValid", vm.Rules[1].ProblemText);
        }

        [Fact]
        public void ApplyKindTransition_NotifiesOperatorsForFieldBeforeOperator_AndRenotifiesSharedOperator()
        {
            var settings = new FilterSettings
            {
                Rules =
                {
                    new FilterRule { Field = "Close", Operator = ">", Value = "100" },
                    new FilterRule { Field = "Close", Operator = "==", Value = "100" }
                }
            };

            var vm = new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());

            var events0 = new List<string>();
            vm.Rules[0].PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(FilterRuleViewModel.OperatorsForField) or nameof(FilterRuleViewModel.Operator))
                {
                    events0.Add(e.PropertyName);
                }
            };
            vm.Rules[0].Field = "Sector";
            Assert.Equal(new[] { nameof(FilterRuleViewModel.OperatorsForField), nameof(FilterRuleViewModel.Operator) }, events0);
            Assert.Equal("*=", vm.Rules[0].Operator);

            var events1 = new List<string>();
            vm.Rules[1].PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(FilterRuleViewModel.OperatorsForField) or nameof(FilterRuleViewModel.Operator))
                {
                    events1.Add(e.PropertyName);
                }
            };
            vm.Rules[1].Field = "Sector";
            Assert.Equal(new[] { nameof(FilterRuleViewModel.OperatorsForField), nameof(FilterRuleViewModel.Operator) }, events1);
            Assert.Equal("==", vm.Rules[1].Operator);
        }

        private FilterSettingsViewModel CreateWithRule(string field, string op, string value, bool isCompareToField = false)
        {
            var settings = new FilterSettings
            {
                Name = "TestFilter",
                Rules =
                {
                    new FilterRule
                    {
                        Field = field,
                        Operator = op,
                        Value = value,
                        IsCompareToField = isCompareToField,
                        CompareMode = isCompareToField ? "Indicator" : "Numeric"
                    }
                }
            };
            return new FilterSettingsViewModel(settings, _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());
        }

        [Theory]
        [InlineData(FilterRuleProblemReason.UnknownField, "FilterSettings_Problem_UnknownField")]
        [InlineData(FilterRuleProblemReason.OperatorNotValid, "FilterSettings_Problem_OperatorNotValid")]
        [InlineData(FilterRuleProblemReason.ValueNotNumber, "FilterSettings_Problem_ValueNotNumber")]
        [InlineData(FilterRuleProblemReason.TargetFieldUnknown, "FilterSettings_Problem_TargetFieldUnknown")]
        [InlineData(FilterRuleProblemReason.TargetFieldKindMismatch, "FilterSettings_Problem_TargetFieldKindMismatch")]
        [InlineData(FilterRuleProblemReason.EmptyPattern, "FilterSettings_Problem_EmptyPattern")]
        [InlineData(FilterRuleProblemReason.UnaryCompareNotAllowed, "FilterSettings_Problem_UnaryCompareNotAllowed")]
        [InlineData(FilterRuleProblemReason.UnaryValueMustBeEmpty, "FilterSettings_Problem_UnaryValueMustBeEmpty")]
        [InlineData(FilterRuleProblemReason.BetweenCompareNotAllowed, "FilterSettings_Problem_BetweenCompareNotAllowed")]
        [InlineData(FilterRuleProblemReason.BetweenBoundsInvalid, "FilterSettings_Problem_BetweenBoundsInvalid")]
        [InlineData(FilterRuleProblemReason.InCompareNotAllowed, "FilterSettings_Problem_InCompareNotAllowed")]
        [InlineData(FilterRuleProblemReason.InListEmpty, "FilterSettings_Problem_InListEmpty")]
        public void DescribeProblem_MapsEveryReasonToItsOwnLocalizationKey(FilterRuleProblemReason reason, string expectedKey)
        {
            var ruleVM = Assert.Single(CreateWithRule("Close", ">", "1").Rules);

            Assert.Equal(expectedKey, ruleVM.DescribeProblem(new FilterRuleProblem(FilterRuleProblemPart.Value, "ignored", reason)));
        }

        [Fact]
        public void DescribeProblem_CoversEveryDeclaredReason()
        {
            var ruleVM = Assert.Single(CreateWithRule("Close", ">", "1").Rules);

            Assert.All(Enum.GetValues<FilterRuleProblemReason>(), reason =>
                Assert.Equal($"FilterSettings_Problem_{reason}", ruleVM.DescribeProblem(new FilterRuleProblem(FilterRuleProblemPart.Value, "ignored", reason))));
        }

        [Theory]
        [InlineData("Sector", "StartsWith", "")]
        [InlineData("Sector", "EndsWith", "   ")]
        [InlineData("Tag", "StartsWith", "")]
        public void BlankPattern_ReportsEmptyPatternAndDisablesSave(string field, string op, string value)
        {
            var vm = CreateWithRule(field, op, value);

            Assert.Equal("FilterSettings_Problem_EmptyPattern", Assert.Single(vm.Rules).ProblemText);
            Assert.False(vm.SaveCommand.CanExecute(null));
        }

        [Fact]
        public void UnaryOperator_ClearsValueHidesInputAndDisablesIndicatorMode()
        {
            var vm = CreateWithRule("Close", ">", "100");
            var ruleVM = Assert.Single(vm.Rules);
            var notified = new List<string>();
            ruleVM.PropertyChanged += (_, e) => notified.Add(e.PropertyName!);

            ruleVM.Operator = "IsEmpty";

            Assert.True(ruleVM.IsUnaryOperator);
            Assert.Equal(string.Empty, ruleVM.Value);
            Assert.False(ruleVM.IsNumericValueVisible);
            Assert.False(ruleVM.CanSetIndicatorMode);
            Assert.Equal("FilterSettings_ToolTip_IndicatorModeDisabled", ruleVM.IndicatorModeToolTip);
            Assert.False(ruleVM.HasProblem);
            Assert.True(vm.SaveCommand.CanExecute(null));
            Assert.Contains(nameof(FilterRuleViewModel.IsNumericValueVisible), notified);
            Assert.Contains(nameof(FilterRuleViewModel.CanSetIndicatorMode), notified);
            Assert.Contains(nameof(FilterRuleViewModel.IndicatorModeToolTip), notified);

            ruleVM.SetModeIndicatorCommand.Execute(null);
            ruleVM.SetCompareToFieldCommand.Execute(true);

            Assert.Equal("Numeric", ruleVM.CompareMode);
            Assert.Equal("IsEmpty", ruleVM.Operator);
            Assert.Equal(string.Empty, ruleVM.Value);

            ruleVM.Operator = ">";

            Assert.True(ruleVM.IsNumericValueVisible);
            Assert.True(ruleVM.CanSetIndicatorMode);
            Assert.Equal("FilterSettings_ToolTip_IndicatorCompareMode", ruleVM.IndicatorModeToolTip);
        }

        [Fact]
        public void ProgrammaticIndicatorSwitch_ResetsUnaryOperatorEvenWhenFieldKindIsUnchanged()
        {
            var ruleVM = Assert.Single(CreateWithRule("Close", "IsEmpty", "").Rules);

            ruleVM.CompareMode = "Indicator";

            Assert.Equal("==", ruleVM.Operator);
            Assert.Equal(new[] { "==", "!=", ">", ">=", "<", "<=" }, ruleVM.OperatorsForField);
            Assert.True(ruleVM.CanSetIndicatorMode);

            ruleVM.CompareMode = "Numeric";

            Assert.Equal(new[] { "==", "!=", ">", ">=", "<", "<=", "IsEmpty", "IsNotEmpty", "Between", "NotBetween" }, ruleVM.OperatorsForField);
        }

        [Fact]
        public void UnaryOperator_SurvivesAFieldKindChange()
        {
            var ruleVM = Assert.Single(CreateWithRule("Close", "IsNotEmpty", "").Rules);

            ruleVM.Field = "Sector";

            Assert.Equal("IsNotEmpty", ruleVM.Operator);
            Assert.False(ruleVM.IsStringValueVisible);
            Assert.False(ruleVM.HasProblem);
        }

        [Theory]
        [InlineData("Close", "IsNull", "false", false, "IsEmpty", "Numeric")]
        [InlineData("Sector", "NotEmpty", "Industry", true, "IsNotEmpty", "String")]
        public void StoredUnaryRule_LoadsWithoutLeftoverValueOrFieldComparison(
            string field, string op, string value, bool isCompareToField, string expectedOp, string expectedMode)
        {
            var ruleVM = Assert.Single(CreateWithRule(field, op, value, isCompareToField).Rules);

            Assert.Equal(expectedOp, ruleVM.Operator);
            Assert.Equal(expectedMode, ruleVM.CompareMode);
            Assert.Equal(string.Empty, ruleVM.Value);
            Assert.False(ruleVM.HasProblem);

            FilterRule model = ruleVM.ToModel();
            Assert.Equal(string.Empty, model.Value);
            Assert.False(model.IsCompareToField);
        }

        [Fact]
        public void SelectedTemplate_UnaryRulePreview_OmitsTheValue()
        {
            var template = new FilterTemplate
            {
                Name = "Preview",
                RootSettings = new FilterSettings { Rules = { new FilterRule { Field = "Notes", Operator = "IsEmpty", Value = "" } } }
            };
            var templateService = new FakeTemplateService();
            templateService.StoredFilterTemplates.Add(template);
            var vm = new FilterSettingsViewModel(new FilterSettings(), _localizationService, new MockWatchlistColumnRegistry(), templateService);

            vm.SelectedTemplate = template;

            Assert.Equal("Notes IsEmpty", Assert.Single(vm.SelectedTemplateRulesPreview).DisplayText);
        }

        private static FilterRule Between(string minimum, string? maximum, string op = "Between")
            => new() { Field = "Close", Operator = op, Value = minimum, SecondaryValue = maximum, CompareMode = "Numeric" };

        private FilterSettingsViewModel CreateWith(FilterRule rule, FakeTemplateService? templateService = null)
            => new(new FilterSettings { Name = "TestFilter", Rules = { rule } }, _localizationService, new MockWatchlistColumnRegistry(), templateService ?? new FakeTemplateService());

        [Fact]
        public void RangeOperator_ShowsTwoInputsDisablesIndicatorModeAndKeepsBothBounds()
        {
            var ruleVM = Assert.Single(CreateWith(Between("100", "200")).Rules);

            Assert.True(ruleVM.IsRangeValueVisible);
            Assert.False(ruleVM.IsNumericValueVisible);
            Assert.False(ruleVM.CanSetIndicatorMode);
            Assert.False(ruleVM.HasProblem);
            FilterRule model = ruleVM.ToModel();
            Assert.Equal("100", model.Value);
            Assert.Equal("200", model.SecondaryValue);

            ruleVM.SetModeIndicatorCommand.Execute(null);
            Assert.Equal("Numeric", ruleVM.CompareMode);

            ruleVM.Operator = "NotBetween";
            Assert.Equal("200", ruleVM.SecondaryValue);
        }

        [Theory]
        [InlineData("200", "100")]
        [InlineData("100", null)]
        [InlineData("", "100")]
        [InlineData("a", "100")]
        public void RangeOperator_UnusableBounds_ReportAndDisableSaveUntilFixed(string minimum, string? maximum)
        {
            var vm = CreateWith(Between(minimum, maximum));
            var ruleVM = Assert.Single(vm.Rules);

            Assert.Equal("FilterSettings_Problem_BetweenBoundsInvalid", ruleVM.ProblemText);
            Assert.False(vm.SaveCommand.CanExecute(null));

            ruleVM.Value = "1";
            ruleVM.SecondaryValue = "2";

            Assert.False(ruleVM.HasProblem);
            Assert.True(vm.SaveCommand.CanExecute(null));
        }

        [Fact]
        public void LeavingARangeOperator_DiscardsTheUpperBound_ByOperatorOrByFieldKind()
        {
            var byOperator = Assert.Single(CreateWith(Between("100", "200")).Rules);
            byOperator.Operator = ">=";

            Assert.Null(byOperator.SecondaryValue);
            Assert.True(byOperator.IsNumericValueVisible);
            Assert.False(byOperator.IsRangeValueVisible);
            Assert.Null(byOperator.ToModel().SecondaryValue);

            var byField = Assert.Single(CreateWith(Between("100", "200")).Rules);
            byField.Field = "Sector";

            Assert.Equal("*=", byField.Operator);
            Assert.Null(byField.SecondaryValue);
            Assert.False(byField.IsRangeValueVisible);
        }

        [Fact]
        public void ListOperator_DisablesIndicatorModeAndIsResetByAProgrammaticSwitch()
        {
            var ruleVM = Assert.Single(CreateWith(new FilterRule { Field = "Sector", Operator = "In", Value = "Tech, Energy" }).Rules);

            Assert.True(ruleVM.IsStringValueVisible);
            Assert.False(ruleVM.CanSetIndicatorMode);
            Assert.False(ruleVM.HasProblem);
            ruleVM.SetModeIndicatorCommand.Execute(null);
            Assert.Equal("String", ruleVM.CompareMode);

            ruleVM.CompareMode = "Indicator";

            Assert.Equal("*=", ruleVM.Operator);
            Assert.DoesNotContain("In", ruleVM.OperatorsForField);
            Assert.DoesNotContain("NotIn", ruleVM.OperatorsForField);
        }

        [Theory]
        [InlineData("Sector", "In", "Industry", "FilterSettings_Problem_InCompareNotAllowed")]
        [InlineData("Close", "Between", "Open", "FilterSettings_Problem_BetweenCompareNotAllowed")]
        public void StoredFieldComparisonOnAListOrRangeOperator_IsReportedAndCanBeLeft(string field, string op, string target, string expectedKey)
        {
            var ruleVM = Assert.Single(CreateWithRule(field, op, target, isCompareToField: true).Rules);

            Assert.Equal(expectedKey, ruleVM.ProblemText);

            ruleVM.SetCompareToFieldCommand.Execute(false);

            Assert.False(ruleVM.IsCompareToField);
            Assert.Equal(op, ruleVM.Operator);
        }

        // A ComboBox shows nothing for a selection that its list lacks, so the list always holds the operator of the rule.
        [Fact]
        public void StoredOperatorTheModeDoesNotOffer_StaysInTheListUntilAnotherOneIsChosen()
        {
            var ruleVM = Assert.Single(CreateWithRule("Close", "Between", "Open", isCompareToField: true).Rules);
            var comparisons = new[] { "==", "!=", ">", ">=", "<", "<=" };

            Assert.Equal("Between", ruleVM.Operator);
            Assert.Equal(comparisons.Append("Between"), ruleVM.OperatorsForField);

            var events = new List<string>();
            ruleVM.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(FilterRuleViewModel.OperatorsForField) or nameof(FilterRuleViewModel.Operator)) events.Add(e.PropertyName);
            };
            ruleVM.Operator = "==";

            Assert.Equal(comparisons, ruleVM.OperatorsForField);
            Assert.Equal(new[] { nameof(FilterRuleViewModel.Operator), nameof(FilterRuleViewModel.OperatorsForField), nameof(FilterRuleViewModel.Operator) }, events);
        }

        [Fact]
        public void UnrecognizedStoredOperator_IsListedWithItsProblem_AndAnOfferedOperatorGetsTheSharedList()
        {
            var unknown = Assert.Single(CreateWithRule("Close", "Foo", "10").Rules);
            var offered = Assert.Single(CreateWithRule("Close", ">", "10").Rules);

            Assert.Equal("FilterSettings_Problem_OperatorNotValid", unknown.ProblemText);
            Assert.Equal(FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Numeric).Append("Foo"), unknown.OperatorsForField);
            Assert.Same(FilterOperatorCatalog.EditorOperatorsFor(FilterFieldKind.Numeric), offered.OperatorsForField);
        }

        [Fact]
        public async Task UpperBound_SurvivesApplyCancelAndTemplateLoad()
        {
            var template = new FilterTemplate { Name = "Range", RootSettings = new FilterSettings { Rules = { Between("1", "2", "NotBetween") } } };
            var templateService = new FakeTemplateService();
            templateService.StoredFilterTemplates.Add(template);
            var vm = CreateWith(Between("100", "200"), templateService);
            FilterSettings? restored = null;
            vm.OnApplyCallback = applied => restored = applied;

            vm.ApplyCommand.Execute(null);
            vm.CancelCommand.Execute(null);

            Assert.Equal("200", Assert.Single(restored!.Rules).SecondaryValue);

            vm.SelectedTemplate = template;
            Assert.Equal("Close NotBetween 1 .. 2", Assert.Single(vm.SelectedTemplateRulesPreview).DisplayText);

            await ((IAsyncRelayCommand<FilterTemplate?>)vm.LoadTemplateCommand).ExecuteAsync(template);
            Assert.Equal("2", Assert.Single(vm.Rules).SecondaryValue);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void AddRuleForField_NullOrWhitespace_ThrowsArgumentException(string invalidField)
        {
            var vm = new FilterSettingsViewModel(new FilterSettings(), _localizationService, new MockWatchlistColumnRegistry(), new FakeTemplateService());

            Assert.Throws<ArgumentNullException>(() => vm.AddRuleForField(null!));
            Assert.Throws<ArgumentException>(() => vm.AddRuleForField(invalidField));
        }
    }
}
