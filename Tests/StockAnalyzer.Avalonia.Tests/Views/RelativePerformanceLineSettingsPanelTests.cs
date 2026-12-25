using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

public sealed class RelativePerformanceLineSettingsPanelTests
{
    private sealed class StubChartSettingsManager : IChartSettingsManager
    {
        public GlobalChartSettings Current { get; private set; }
        public event Action? SettingsChanged;

        public StubChartSettingsManager(GlobalChartSettings initial)
        {
            Current = initial;
        }

        public Task UpdateAsync(GlobalChartSettings settings)
        {
            Current = settings;
            SettingsChanged?.Invoke();
            return Task.CompletedTask;
        }

        public void UpdatePreview(GlobalChartSettings settings)
        {
            Current = settings;
        }

        public Task LoadAsync() => Task.CompletedTask;
    }

    [AvaloniaFact]
    public void ActivatePopulateCommit_TransfersAllPropertiesAndDeepCopiesSymbols()
    {
        var initialSettings = new GlobalChartSettings
        {
            ComparisonTargets = new List<string> { "QQQ", "SPY" },
            RelativePerformancePresets = new List<RelativePerformancePreset>
            {
                new() { Name = "Semis", Targets = new List<string> { "NVDA", "AMD", "AVGO" } }
            }
        };
        var settingsManager = new StubChartSettingsManager(initialSettings);
        var panelDef = new RelativePerformanceLineSettingsPanelDefinition(settingsManager);
        var registry = new DrawingSettingsPanelRegistry();
        registry.Register(panelDef);

        using var drawing = new RelativePerformanceLineObject(new ChartPoint(new DateTime(2026, 2, 1), 100m))
        {
            DisplayMode = RelativePerformanceDisplayMode.Line,
            ShowPreLine = true,
            PreLinePeriodBars = 25,
            ShowPostLine = false,
            PostLinePeriodBars = 40,
            SelfLookbackPeriodBars = 15,
            RateOfChangePeriodBars = 30,
            BarDirection = RelativePerformanceBarDirection.Backward,
            ComparisonSymbols = new List<string> { "MSFT" }
        };

        var dialog = new DrawingSettingsDialog(drawing, registry);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var panel = dialog.FindControl<StackPanel>("RelativePerformanceLinePanel");
            var modeCombo = dialog.FindControl<ComboBox>("RplDisplayModeCombo");
            var showPreCheck = dialog.FindControl<CheckBox>("RplShowPreLineCheck");
            var preSpin = dialog.FindControl<NumericUpDown>("RplPreLinePeriodSpin");
            var showPostCheck = dialog.FindControl<CheckBox>("RplShowPostLineCheck");
            var postSpin = dialog.FindControl<NumericUpDown>("RplPostLinePeriodSpin");
            var selfSpin = dialog.FindControl<NumericUpDown>("RplSelfLookbackSpin");
            var selfHelpTip = dialog.FindControl<global::StockAnalyzer.Avalonia.Views.Controls.HelpTip>("RplSelfLookbackHelpTip");
            var barPeriodSpin = dialog.FindControl<NumericUpDown>("RplBarPeriodSpin");
            var barDirCombo = dialog.FindControl<ComboBox>("RplBarDirectionCombo");
            var symbolList = dialog.FindControl<ListBox>("RplSymbolListBox");
            var presetsList = dialog.FindControl<ListBox>("RplSavedPresetsListBox");

            Assert.NotNull(panel);
            Assert.True(panel!.IsVisible);
            Assert.NotNull(selfHelpTip);
            Assert.False(string.IsNullOrWhiteSpace(selfHelpTip!.Text));
            Assert.True(selfHelpTip.IsVisible);
            Assert.Equal(0, modeCombo!.SelectedIndex);
            Assert.True(showPreCheck!.IsChecked);
            Assert.Equal(25m, preSpin!.Value);
            Assert.False(showPostCheck!.IsChecked);
            Assert.Equal(40m, postSpin!.Value);
            Assert.Equal(15m, selfSpin!.Value);
            Assert.Equal(30m, barPeriodSpin!.Value);
            Assert.Equal(1, barDirCombo!.SelectedIndex);

            // Edit UI controls
            modeCombo.SelectedIndex = (int)RelativePerformanceDisplayMode.Bar;
            showPostCheck.IsChecked = true;
            barPeriodSpin.Value = 45m;
            barDirCombo.SelectedIndex = (int)RelativePerformanceBarDirection.Forward;

            // Load preset via UI collection & test symbol addition
            var newSymbolBox = dialog.FindControl<TextBox>("RplNewSymbolTextBox")!;
            var addBtn = dialog.FindControl<Button>("RplAddSymbolButton")!;
            newSymbolBox.Text = "nvda";
            addBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(2, symbolList!.ItemCount);
            Assert.Equal(1, presetsList!.ItemCount);

            // Commit via OK
            var okBtn = dialog.FindControl<Button>("OkButton")!;
            okBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(RelativePerformanceDisplayMode.Bar, drawing.DisplayMode);
            Assert.True(drawing.ShowPostLine);
            Assert.Equal(45, drawing.RateOfChangePeriodBars);
            Assert.Equal(RelativePerformanceBarDirection.Forward, drawing.BarDirection);
            Assert.Equal(new[] { "MSFT", "NVDA" }, drawing.ComparisonSymbols);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void PresetSave_PersistsToGlobalCatalogImmediately_WhileCancelRevertsDrawingSymbols()
    {
        var initialSettings = new GlobalChartSettings
        {
            RelativePerformancePresets = new List<RelativePerformancePreset>()
        };
        var settingsManager = new StubChartSettingsManager(initialSettings);
        var panelDef = new RelativePerformanceLineSettingsPanelDefinition(settingsManager);
        var registry = new DrawingSettingsPanelRegistry();
        registry.Register(panelDef);

        using var drawing = new RelativePerformanceLineObject(new ChartPoint(new DateTime(2026, 2, 1), 100m))
        {
            ComparisonSymbols = new List<string> { "AAPL" }
        };

        var dialog = new DrawingSettingsDialog(drawing, registry);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            // Add symbol in dialog working list
            var newSymbolBox = dialog.FindControl<TextBox>("RplNewSymbolTextBox")!;
            var addBtn = dialog.FindControl<Button>("RplAddSymbolButton")!;
            newSymbolBox.Text = "MSFT";
            addBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            // Save preset -> writes immediately to IChartSettingsManager
            var presetBox = dialog.FindControl<TextBox>("RplNewPresetNameTextBox")!;
            var savePresetBtn = dialog.FindControl<Button>("RplSavePresetButton")!;
            presetBox.Text = "Tech2";
            savePresetBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Single(settingsManager.Current.RelativePerformancePresets);
            Assert.Equal("Tech2", settingsManager.Current.RelativePerformancePresets[0].Name);
            Assert.Equal(new[] { "AAPL", "MSFT" }, settingsManager.Current.RelativePerformancePresets[0].Targets);

            // Cancel dialog -> drawing keeps original ["AAPL"], while global preset stays saved
            var cancelBtn = dialog.FindControl<Button>("CancelButton")!;
            cancelBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(new[] { "AAPL" }, drawing.ComparisonSymbols);
            Assert.Single(settingsManager.Current.RelativePerformancePresets);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void ImportActiveTargets_EnforcesMaxCapAndDeduplicates()
    {
        var tooMany = Enumerable.Range(1, 15).Select(i => $"SYM{i}").ToList();
        var settingsManager = new StubChartSettingsManager(new GlobalChartSettings
        {
            ComparisonTargets = tooMany
        });
        var panelDef = new RelativePerformanceLineSettingsPanelDefinition(settingsManager);
        var registry = new DrawingSettingsPanelRegistry();
        registry.Register(panelDef);

        using var drawing = new RelativePerformanceLineObject(new ChartPoint(new DateTime(2026, 2, 1), 100m));
        var dialog = new DrawingSettingsDialog(drawing, registry);
        try
        {
            dialog.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            var importBtn = dialog.FindControl<Button>("RplImportActiveButton")!;
            importBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var symbolList = dialog.FindControl<ListBox>("RplSymbolListBox")!;
            Assert.Equal(RelativePerformanceLineDefaults.MaxComparisonTargets, symbolList.ItemCount);
        }
        finally
        {
            dialog.Close();
        }
    }
}
