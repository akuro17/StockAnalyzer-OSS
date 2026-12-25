using System;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// A color change that arrives inside the throttle interval is applied later on the UI thread; when several arrive, the last one is what
/// ends up applied (each call cancels the delayed update of the call before it).
/// </summary>
public class ThemeSettingsViewModelThrottleTests
{
    private static async Task PumpUiThread(TimeSpan duration)
    {
        var until = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task TheLastColorOfARapidSequenceIsApplied()
    {
        var themeManager = new ThemeManager();
        var vm = new ThemeSettingsViewModel(themeManager);
        var first = IndicatorColor.FromUInt(0xFF112233);
        var second = IndicatorColor.FromUInt(0xFF445566);
        var last = IndicatorColor.FromUInt(0xFF778899);

        vm.GridColor = first;     // the first change applies at once
        vm.GridColor = second;    // inside the throttle interval: delayed
        vm.GridColor = last;      // replaces the delayed one
        await PumpUiThread(TimeSpan.FromMilliseconds(500));

        Assert.Equal(last, themeManager.GetCurrentColors()[ThemeColorKey.Grid]);
        vm.Dispose();
    }

    [AvaloniaFact]
    public async Task ADelayedColorIsNotAppliedAfterDispose()
    {
        var themeManager = new ThemeManager();
        var vm = new ThemeSettingsViewModel(themeManager);
        var before = themeManager.GetCurrentColors()[ThemeColorKey.Grid];

        vm.GridColor = IndicatorColor.FromUInt(0xFF010203);   // applies at once
        var afterFirst = themeManager.GetCurrentColors()[ThemeColorKey.Grid];
        vm.GridColor = IndicatorColor.FromUInt(0xFF040506);   // delayed
        vm.Dispose();
        await PumpUiThread(TimeSpan.FromMilliseconds(300));

        Assert.NotEqual(before, afterFirst);
        Assert.Equal(afterFirst, themeManager.GetCurrentColors()[ThemeColorKey.Grid]);
    }

    [AvaloniaFact]
    public async Task RevertChanges_CancelsPendingTrailingUpdate()
    {
        var themeManager = new ThemeManager();
        var vm = new ThemeSettingsViewModel(themeManager);
        var snapshotColor = themeManager.GetCurrentColors()[ThemeColorKey.Grid];

        vm.GridColor = IndicatorColor.FromUInt(0xFF112233); // leading immediate
        vm.GridColor = IndicatorColor.FromUInt(0xFF99AABB); // pending 75ms trailing
        vm.RevertChanges();
        await PumpUiThread(TimeSpan.FromMilliseconds(200));

        Assert.Equal(snapshotColor, themeManager.GetCurrentColors()[ThemeColorKey.Grid]);
        vm.Dispose();
    }

    [AvaloniaFact]
    public async Task RapidChangesWithin75ms_CoalesceToTrailingUpdateAfter75msWindow()
    {
        var themeManager = new ThemeManager();
        var vm = new ThemeSettingsViewModel(themeManager);
        var first = IndicatorColor.FromUInt(0xFF123456);
        var trailing = IndicatorColor.FromUInt(0xFF654321);

        vm.GridColor = first;    // leading immediate
        vm.GridColor = trailing; // scheduled for 75ms
        await PumpUiThread(TimeSpan.FromMilliseconds(20));
        // Still within 75ms debounce window -> trailing has not yet fired
        Assert.Equal(first, themeManager.GetCurrentColors()[ThemeColorKey.Grid]);

        await PumpUiThread(TimeSpan.FromMilliseconds(200));
        Assert.Equal(trailing, themeManager.GetCurrentColors()[ThemeColorKey.Grid]);
        vm.Dispose();
    }
}
