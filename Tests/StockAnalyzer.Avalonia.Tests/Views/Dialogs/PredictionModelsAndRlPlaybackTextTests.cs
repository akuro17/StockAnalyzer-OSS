using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views.Dialogs;

/// <summary>
/// Prediction Models and RL Playback texts: the ensemble remove button names what it removes from, the temporary model test names no folder variable, and the RL Playback
/// page puts its explanation behind a "?" while the missing-agent message sits right under the heading and the scope notice (a disclaimer) stays visible.
/// </summary>
public sealed class PredictionModelsAndRlPlaybackTextTests
{
    private static string AvaloniaPath(params string[] parts) => Path.Combine(new[] { TestRepositoryRoot.Find(), "StockAnalyzer.Avalonia" }.Concat(parts).ToArray());

    private static Dictionary<string, string> LoadLocale(string fileName)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(AvaloniaPath("Resources", "Locales", fileName)));
        return document.RootElement.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.String)
            .ToDictionary(p => p.Name, p => p.Value.GetString() ?? string.Empty);
    }

    [Theory]
    [InlineData("en.json", "Remove from ensemble", "Test temporary model", "Select temporary ONNX model")]
    // Non-English locale values are written as \u escapes: the source stays English-only.
    [InlineData("ja.json", "\u30A2\u30F3\u30B5\u30F3\u30D6\u30EB\u304B\u3089\u524A\u9664", "\u4E00\u6642\u30E2\u30C7\u30EB\u306E\u52D5\u4F5C\u30C6\u30B9\u30C8", "\u4E00\u6642 ONNX\u30E2\u30C7\u30EB\u306E\u9078\u629E")]
    public void TheRenamedTexts_AreSetInBothLocales(string localeFile, string remove, string testTemp, string title)
    {
        var locale = LoadLocale(localeFile);

        Assert.Equal(remove, locale["Settings_Ensemble_Remove"]);
        Assert.Equal(testTemp, locale["PredictionModels_TestTempModel"]);
        Assert.Equal(title, locale["PredictionModels_TestTempModel_Title"]);
        Assert.DoesNotContain("%Temp%", locale["PredictionModels_TestTempModel"]);
        Assert.DoesNotContain("%Temp%", locale["PredictionModels_TestTempModel_Title"]);
    }

    [Theory]
    [InlineData("en.json", "Remove from list")]
    // Non-English locale values are written as \u escapes: the source stays English-only.
    [InlineData("ja.json", "\u4E00\u89A7\u304B\u3089\u524A\u9664")]
    public void TheModelGenerationsRemoveText_IsUnchanged(string localeFile, string expected)
    {
        Assert.Equal(expected, LoadLocale(localeFile)["Settings_ModelGenerations_Remove"]);
    }

    [Fact]
    public void TheEnsembleRemoveKey_IsUsedOnlyByTheEnsembleButton()
    {
        string view = File.ReadAllText(AvaloniaPath("Views", "Dialogs", "PredictionModelsView.axaml"));

        Assert.Equal(1, view.Split("Settings_Ensemble_Remove").Length - 1);
    }

    [Fact]
    public void TheRlPlaybackPage_HasTheDescriptionBehindAHelpTip_AndTheEmptyMessageBeforeTheScopeNotice()
    {
        string xaml = File.ReadAllText(AvaloniaPath("Views", "Dialogs", "RlPlaybackView.axaml"));

        int title = xaml.IndexOf("Text=\"{l:Localize Settings_RlPlayback_Title}\"", System.StringComparison.Ordinal);
        int help = xaml.IndexOf("<controls:HelpTip Text=\"{l:Localize Settings_RlPlayback_Description}\"", System.StringComparison.Ordinal);
        int empty = xaml.IndexOf("Text=\"{l:Localize Settings_RlPlayback_Empty}\"", System.StringComparison.Ordinal);
        int scope = xaml.IndexOf("Text=\"{l:Localize Settings_RlPlayback_Scope}\"", System.StringComparison.Ordinal);

        Assert.True(title >= 0 && help > title && empty > help && scope > empty, "Expected the order: title, help tip, empty message, scope notice.");
        Assert.DoesNotContain("<TextBlock Text=\"{l:Localize Settings_RlPlayback_Description}\"", xaml);
    }
}
