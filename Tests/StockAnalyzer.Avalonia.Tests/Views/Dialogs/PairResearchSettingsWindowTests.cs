#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views.Dialogs;
using StockAnalyzer.Core.Services.PairTrading;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Dialogs;

public sealed class PairResearchSettingsWindowTests
{
    [AvaloniaFact]
    public async Task ActualSettingsRouteAppliesThenReopensAndCancelsWithoutWritingDrafts()
    {
        string path = Path.Combine(Path.GetTempPath(), $"sa_pair_research_window_{Guid.NewGuid():N}.json");
        var settings = new PairWalkForwardSettingsStore(path);
        using ServiceProvider services = CreateServices(settings);
        string locale = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize("en");
        try
        {
            var first = await MountAsync(services);
            try
            {
                Assert.Equal("2520", Control<TextBox>(first.Window, "PairResearch_OosBudget").Watermark);
                Assert.Contains("No real-market calculation",
                    Control<TextBlock>(first.Window, "PairResearch_UnavailableRoute").Text);
                Assert.Contains("strictPriceBasis", Control<SelectableTextBlock>(first.Window, "PairResearch_McpStrictExample").Text);
                Assert.Contains("includeFrozenByDiagnostics",
                    Control<SelectableTextBlock>(first.Window, "PairResearch_McpByExample").Text);

                SetText(first.Window, "PairResearch_OosBudget", "12");
                SetText(first.Window, "PairResearch_SimulationBudget", "2");
                SetText(first.Window, "PairResearch_PairDateBudget", "86");
                SetText(first.Window, "PairResearch_DefaultWindows", "2");
                SetText(first.Window, "PairResearch_PsrFloor", "4");
                EnterPreviewInputs(first.Window);
                CheckPreview(first.Window);
                Assert.Contains("86 pair-date slots", Control<TextBlock>(first.Window, "PairResearch_PreviewResult").Text);
                Assert.False(File.Exists(path));

                Assert.NotNull(FooterButton(first.Window, first.Owner.SaveAllChangesCommand));
                await first.Owner.SaveAllChangesCommand.ExecuteAsync(null);
                Assert.True(first.Window.IsVisible);
                Assert.False(first.Owner.IsAnyModified);
                Assert.Equal(86, (await settings.LoadAsync()).Preferences!.PairDateVisitBudget);
            }
            finally
            {
                first.Window.Close();
            }

            var second = await MountAsync(services);
            try
            {
                Assert.Equal("86", Control<TextBox>(second.Window, "PairResearch_PairDateBudget").Text);
                Assert.Equal("4", Control<TextBox>(second.Window, "PairResearch_PsrFloor").Text);
                EnterPreviewInputs(second.Window);
                CheckPreview(second.Window);
                Assert.Contains("86 pair-date slots", Control<TextBlock>(second.Window, "PairResearch_PreviewResult").Text);

                SetText(second.Window, "PairResearch_PairDateBudget", "85");
                Assert.False(second.Page.HasPreviewMessage);
                CheckPreview(second.Window);
                Assert.Contains("pair-date estimate exceeds", Control<TextBlock>(second.Window, "PairResearch_PreviewResult").Text);
                Assert.NotNull(FooterButton(second.Window, second.Owner.DiscardAndCloseCommand));
                await second.Owner.DiscardAndCloseCommand.ExecuteAsync(null);
                Assert.False(second.Window.IsVisible);
                Assert.Equal(86, (await settings.LoadAsync()).Preferences!.PairDateVisitBudget);
            }
            finally
            {
                if (second.Window.IsVisible) second.Window.Close();
            }
        }
        finally
        {
            LocalizationManager.Instance.Initialize(locale);
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    [AvaloniaFact]
    public async Task InvalidValueDoesNotCloseOrReplaceSavedSettings()
    {
        string path = Path.Combine(Path.GetTempPath(), $"sa_pair_research_save_{Guid.NewGuid():N}.json");
        var settings = new PairWalkForwardSettingsStore(path);
        var initial = await settings.LoadAsync();
        await settings.SaveAsync(new(MinimumPsrSessions: 31), initial);
        using ServiceProvider services = CreateServices(settings);
        string locale = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.Initialize("ja");
        try
        {
            var rig = await MountAsync(services);
            try
            {
                SetText(rig.Window, "PairResearch_PsrFloor", "3");
                Assert.NotNull(FooterButton(rig.Window, rig.Owner.SaveAndCloseCommand));
                await rig.Owner.SaveAndCloseCommand.ExecuteAsync(null);
                Assert.True(rig.Window.IsVisible);
                Assert.True(rig.Owner.IsAnyModified);
                Assert.True(rig.Page.HasSettingsMessage);
                Assert.Equal(LocalizationManager.Instance["Settings_PairResearch_InvalidPsr"],
                    Control<TextBlock>(rig.Window, "PairResearch_Error").Text);
                Assert.False(rig.Page.SettingsMessage.StartsWith("[", StringComparison.Ordinal));
                Assert.Equal(31, (await settings.LoadAsync()).Preferences!.MinimumPsrSessions);
                await rig.Owner.DiscardAndCloseCommand.ExecuteAsync(null);
            }
            finally
            {
                if (rig.Window.IsVisible) rig.Window.Close();
            }
        }
        finally
        {
            LocalizationManager.Instance.Initialize(locale);
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    private static ServiceProvider CreateServices(PairWalkForwardSettingsStore settings)
    {
        var dialogs = new Mock<IDialogService>();
        dialogs.Setup(d => d.ShowConfirmationAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);
        var services = new ServiceCollection();
        services.AddSingleton<IThemeManager>(new ThemeManager());
        services.AddTransient<ThemeSettingsViewModel>();
        services.AddSingleton(dialogs.Object);
        services.AddSingleton(settings);
        services.AddTransient<PairResearchSettingsViewModel>();
        return services.BuildServiceProvider();
    }

    private static async Task<(SettingsWindow Window, SettingsViewModel Owner, PairResearchSettingsViewModel Page)> MountAsync(
        IServiceProvider services)
    {
        var owner = new SettingsViewModel(services)
        {
            SelectedCategory = SettingsConstants.Categories.Single(c => c.Key == SettingsConstants.Keys.PairResearch),
        };
        var page = Assert.IsType<PairResearchSettingsViewModel>(owner.CurrentPage);
        await page.LoadTask;

        var window = new SettingsWindow { DataContext = owner };
        window.DataTemplates.Add(new ViewLocator());
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(window.GetVisualDescendants().OfType<PairResearchSettingsView>());
        return (window, owner, page);
    }

    private static void EnterPreviewInputs(SettingsWindow window)
    {
        SetText(window, "PairResearch_PreviewStart", "2025-01-02");
        SetText(window, "PairResearch_PreviewEnd", "2025-02-13");
        SetText(window, "PairResearch_PreviewEvaluationDays", "6");
    }

    private static void SetText(SettingsWindow window, string automationId, string value)
    {
        Control<TextBox>(window, automationId).SetCurrentValue(TextBox.TextProperty, value);
        Dispatcher.UIThread.RunJobs();
    }

    private static void CheckPreview(SettingsWindow window)
    {
        Button button = Control<Button>(window, "PairResearch_Preview");
        button.Command!.Execute(button.CommandParameter);
        Dispatcher.UIThread.RunJobs();
    }

    private static T Control<T>(SettingsWindow window, string automationId) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == automationId);

    private static Button FooterButton(SettingsWindow window, object command) =>
        window.GetVisualDescendants().OfType<Button>().Single(b => ReferenceEquals(b.Command, command));
}
