using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Screener;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// The Ticker Dashboard's signals: conditions are registered like Screener conditions (nothing is refused for naming a comparison symbol), their outcomes are applied to the
/// bundles and the six flags, a superseded evaluation is never applied, and Save keeps the evaluated statuses.
/// </summary>
[Collection("MessengerSharedState")]
public sealed class EditTickerNotesDialogSignalTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private sealed record Call(IReadOnlyList<IScreeningCondition> Conditions, CancellationToken Token, TaskCompletionSource<IReadOnlyList<SignalOutcome>> Result);

    private sealed class ControlledEvaluator : ISignalBundleEvaluator
    {
        private readonly List<Call> _calls = new();
        private readonly SemaphoreSlim _started = new(0);

        public Task<IReadOnlyList<SignalOutcome>> EvaluateAsync(string symbol, IReadOnlyList<IScreeningCondition> conditions, CancellationToken ct)
        {
            var call = new Call(conditions, ct, new TaskCompletionSource<IReadOnlyList<SignalOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_calls) _calls.Add(call);
            _started.Release();
            return call.Result.Task;
        }

        public async Task<Call> NextAsync()
        {
            Assert.True(await _started.WaitAsync(Patience), "the evaluation did not start");
            lock (_calls) return _calls[^1];
        }
    }

    private static (EditTickerNotesDialogViewModel Vm, ControlledEvaluator Evaluator) Create(params SignalTargetType[] targets)
    {
        var evaluator = new ControlledEvaluator();
        var vm = new EditTickerNotesDialogViewModel($"SIG{Guid.NewGuid():N}"[..10], signalEvaluator: evaluator);
        foreach (SignalTargetType target in targets)
        {
            vm.BundledConditions.Add(new BundledSignalCondition(target.ToString(), target, new[] { new ScreenerIndicatorEntry() }));
        }

        return (vm, evaluator);
    }

    private static async Task CompleteAsync(EditTickerNotesDialogViewModel vm, Call call, params SignalOutcome[] outcomes)
    {
        call.Result.SetResult(outcomes);
        await vm.PendingEvaluation.WaitAsync(Patience);
    }

    [Fact]
    public async Task OutcomesAreShownWithTheReasonOfAnUnavailableOne()
    {
        var (vm, evaluator) = Create(SignalTargetType.Long, SignalTargetType.Long, SignalTargetType.Short);
        vm.EvaluateSignals();

        await CompleteAsync(vm, await evaluator.NextAsync(),
            new SignalOutcome(true),
            new SignalOutcome(false),
            SignalOutcome.NotEvaluated(ScreenerUnavailableReason.ComparisonSymbolMissing, "GONE"));

        Assert.Equal(new[] { "True", "False", "-" }, vm.BundledConditions.Select(b => b.StatusText));
        Assert.Null(vm.BundledConditions[0].StatusReason);
        Assert.Contains("GONE", vm.BundledConditions[2].StatusReason);
        Assert.True(vm.IsLong);
        Assert.False(vm.IsShort);
    }

    [Fact]
    public async Task TwoTargetsMetAtOnce_KeepBothFlags_AndTheUsersOwnSelectionStillReplacesThem()
    {
        var (vm, evaluator) = Create(SignalTargetType.Long, SignalTargetType.Short, SignalTargetType.ExitLong);
        vm.EvaluateSignals();

        await CompleteAsync(vm, await evaluator.NextAsync(), new SignalOutcome(true), new SignalOutcome(true), new SignalOutcome(false));

        Assert.True(vm.IsLong);
        Assert.True(vm.IsShort);
        Assert.False(vm.IsTPLong);
        Assert.Equal(SignalTargetType.Long, vm.SelectedSignalOption.Type);

        vm.SelectedSignalOption = vm.SignalOptions.First(o => o.Type == SignalTargetType.ExitShort);

        Assert.True(vm.IsTPShort);
        Assert.False(vm.IsLong);
        Assert.False(vm.IsShort);
    }

    [Fact]
    public async Task ASupersededEvaluation_IsCancelledAndNeverApplied()
    {
        var (vm, evaluator) = Create(SignalTargetType.Long);
        vm.EvaluateSignals();
        Call first = await evaluator.NextAsync();
        Task firstRun = vm.PendingEvaluation;
        vm.EvaluateSignals();
        Call second = await evaluator.NextAsync();

        await CompleteAsync(vm, second, new SignalOutcome(false));
        first.Result.SetResult(new[] { new SignalOutcome(true) });
        await firstRun.WaitAsync(Patience);

        Assert.True(first.Token.IsCancellationRequested);
        Assert.Equal("False", vm.BundledConditions[0].StatusText);
        Assert.False(vm.IsLong);
    }

    [Fact]
    public async Task Save_WaitsForTheRunningEvaluationBeforeClosing()
    {
        var (vm, evaluator) = Create(SignalTargetType.Long);
        bool? closed = null;
        vm.CloseAction = result => closed = result;
        vm.EvaluateSignals();
        Call call = await evaluator.NextAsync();

        Task save = vm.SaveCommand.ExecuteAsync(null);

        Assert.False(save.IsCompleted);
        Assert.Null(closed);

        call.Result.SetResult(new[] { new SignalOutcome(true) });
        await save.WaitAsync(Patience);

        Assert.True(closed);
        Assert.Equal("True", UserStrategyMetadataRepository.Instance.GetSignalBundles(vm.Symbol).Single().StatusText);
    }

    [Fact]
    public async Task Dispose_CancelsTheRunningEvaluation()
    {
        var (vm, evaluator) = Create(SignalTargetType.Long);
        vm.EvaluateSignals();
        Call call = await evaluator.NextAsync();

        vm.Dispose();
        call.Result.SetResult(new[] { new SignalOutcome(true) });
        await vm.PendingEvaluation.WaitAsync(Patience);

        Assert.True(call.Token.IsCancellationRequested);
        Assert.Equal("-", vm.BundledConditions[0].StatusText);
    }

    [Fact]
    public void WithoutAnEvaluator_TheSavedStatusStays()
    {
        var vm = new EditTickerNotesDialogViewModel($"SIG{Guid.NewGuid():N}"[..10]);
        vm.BundledConditions.Add(new BundledSignalCondition("b", SignalTargetType.Long) { StatusText = "True", IsHit = true });

        vm.EvaluateSignals();

        Assert.True(vm.PendingEvaluation.IsCompleted);
        Assert.Equal("True", vm.BundledConditions[0].StatusText);
    }

    [Fact]
    public void TheStatusReason_IsNeverSaved()
    {
        string json = System.Text.Json.JsonSerializer.Serialize(new BundledSignalCondition { StatusReason = "only on screen" });

        Assert.Contains("StatusText", json, StringComparison.Ordinal);
        Assert.DoesNotContain("StatusReason", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SPY")]
    [InlineData("")]
    public void RegisteringACorrelationCondition_IsNeverRefused(string comparisonSymbol)
    {
        var dashboard = new EditTickerNotesDialogViewModel("AAPL", indicatorFactory: IndicatorFactory.Default);
        IndicatorRegistrationViewModel vm = dashboard.IndicatorRegistrationViewModel;
        vm.SelectedIndicator = vm.FilteredIndicators.First(item => item.IndicatorType == IndicatorType.Correlation);
        ((ICrossTickerParameter)vm.LeftIndicatorSettings!.ParameterObject!).ComparisonSymbol = comparisonSymbol;

        vm.RegisterIndicatorCommand.Execute(null);

        Assert.Single(vm.ConditionTree.Root.Children);
    }

    /// <summary>The messages of the registration view (here an Offset outside the range) must be visible, not only sent to the toast service.</summary>
    [AvaloniaFact]
    public async Task TheRegistrationView_ShowsItsRefusalsOnScreen()
    {
        var toast = new ToastNotificationService();
        var templates = new Mock<ITemplateService>();
        templates.Setup(s => s.GetAllAsync<ScreenerIndicatorTemplate>(TemplateType.Screener)).ReturnsAsync(new List<ScreenerIndicatorTemplate>());
        var vm = new IndicatorRegistrationViewModel(IndicatorFactory.Default, toastService: toast, templateService: templates.Object);
        var window = new Window { Content = new IndicatorRegistrationView { DataContext = vm }, Width = 1200, Height = 700 };
        var template = new ScreenerIndicatorTemplate { Id = Guid.NewGuid(), Name = "Tpl" };
        template.SetEntries(new[] { new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { Offset = -1 } } });
        try
        {
            window.Show();

            await vm.LoadTemplateCommand.ExecuteAsync(template);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();

            string message = Assert.IsType<string>(toast.NotificationMessage);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == message && text.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }
}
