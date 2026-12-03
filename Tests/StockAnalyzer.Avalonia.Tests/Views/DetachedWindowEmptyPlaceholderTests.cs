using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// An empty Tab Window tells the user to click "+" because the window has no context menu; the main window keeps the right-click text, which is correct there.
/// </summary>
public class DetachedWindowEmptyPlaceholderTests
{
    private const string DetachedKey = "Msg_DetachedEmpty_Placeholder";
    private const string MainWindowKey = "Msg_EmptyPanel_Placeholder";

    private static string AvaloniaPath(params string[] parts) => Path.Combine(new[] { TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia" }.Concat(parts).ToArray());

    private static Dictionary<string, string> LoadLocale(string fileName)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(AvaloniaPath("Resources", "Locales", fileName)));
        return document.RootElement.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.String)
            .ToDictionary(p => p.Name, p => p.Value.GetString() ?? string.Empty);
    }

    [Theory]
    [InlineData("en.json", "Click + to add a tab.")]
    [InlineData("ja.json", "「+」を押してタブを追加してください。")]
    public void TheDetachedEmptyText_ExistsInBothLocales(string localeFile, string expected)
    {
        Assert.Equal(expected, LoadLocale(localeFile)[DetachedKey]);
    }

    [Theory]
    [InlineData("en.json", "Right-click to add functional tabs.")]
    [InlineData("ja.json", "右クリックして機能パネルを追加してください")]
    public void TheMainWindowEmptyText_IsUnchanged(string localeFile, string expected)
    {
        Assert.Equal(expected, LoadLocale(localeFile)[MainWindowKey]);
    }

    [Fact]
    public void TheDetachedWindow_UsesItsOwnKey_AndTheMainWindowKeepsTheRightClickKey()
    {
        var detached = File.ReadAllText(AvaloniaPath("Views", "DetachedWindow.axaml"));
        var main = File.ReadAllText(AvaloniaPath("Views", "MainWindow.axaml"));

        Assert.Contains($"{{l:Localize {DetachedKey}}}", detached);
        Assert.DoesNotContain($"{{l:Localize {MainWindowKey}}}", detached);
        Assert.Contains($"{{l:Localize {MainWindowKey}}}", main);
    }
}
