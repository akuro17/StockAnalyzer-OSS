using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Core.Tests.Theme;

/// <summary>
/// SetThemeMode saves fire-and-forget, so several saves of the same file can overlap. Each one must complete without the
/// "&lt;file&gt;.tmp" collision (which ThemeManager only reports on the console) and leave a valid file (IoHydrationWebAiReview, T3).
/// </summary>
[Collection("ConsoleOutput")]
public sealed class ThemeManagerConcurrentSaveTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"theme-manager-concurrent-{Guid.NewGuid():N}");

    public ThemeManagerConcurrentSaveTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { /* best-effort cleanup */ }
    }

    [Fact]
    public async Task OverlappingSaves_AllSucceed_AndLeaveAValidFile()
    {
        string path = Path.Combine(_directory, "user_theme.json");
        var manager = new ThemeManager(null, path);
        var original = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Task.Run(manager.SaveAsync)));
        }
        finally
        {
            Console.SetOut(original);
        }

        Assert.DoesNotContain("Failed to save theme", captured.ToString());
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
    }

    [Fact]
    public async Task LoadAsync_MissingFile_DoesNotDeadlockWithConcurrentSaves()
    {
        string path = Path.Combine(_directory, "missing_concurrent_theme.json");
        var manager = new ThemeManager(null, path);
        var original = Console.Out;
        Console.SetOut(TextWriter.Null);
        try
        {
            var tasks = Enumerable.Range(0, 10)
                .Select(i => (i & 1) == 0 ? manager.LoadAsync() : manager.SaveAsync())
                .ToArray();
            var allDone = Task.WhenAll(tasks);
            var completed = await Task.WhenAny(allDone, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.Same(allDone, completed);
            await allDone;
            await manager.LastSaveTask;
        }
        finally
        {
            Console.SetOut(original);
        }

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task ConcurrentGetCurrentColorsAndMutations_ReturnConsistentImmutableSnapshots()
    {
        string path = Path.Combine(_directory, "concurrent_theme.json");
        var manager = new ThemeManager(null, path);
        var original = Console.Out;
        Console.SetOut(TextWriter.Null);
        try
        {
            Task writers = Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() =>
            {
                manager.SetThemeMode((i & 1) == 0 ? AppThemeMode.Dark : AppThemeMode.Light);
                manager.ChangeTheme((i & 1) == 0 ? ThemeColors.Dark : ThemeColors.Light);
            })));

            Task readers = Task.WhenAll(Enumerable.Range(0, 40).Select(readerIdx => Task.Run(() =>
            {
                _ = readerIdx;
                for (int r = 0; r < 50; r++)
                {
                    IReadOnlyDictionary<ThemeColorKey, IndicatorColor> snapshot = manager.GetCurrentColors();
                    Assert.Equal(28, snapshot.Count);
                    foreach (var kv in snapshot)
                    {
                        Assert.True(Enum.IsDefined(kv.Key));
                    }
                }
            })));

            await Task.WhenAll(writers, readers);
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}

[CollectionDefinition("ConsoleOutput", DisableParallelization = true)]
public sealed class ConsoleOutputCollection { }
