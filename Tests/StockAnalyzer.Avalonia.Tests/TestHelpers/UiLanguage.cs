using System;
using StockAnalyzer.Avalonia.Services;

namespace StockAnalyzer.Avalonia.Tests.TestHelpers;

/// <summary>
/// Shows the interface in one language for a scope and returns it to English, also when the setup after the switch fails (the localization
/// manager is shared by the whole test process).
/// </summary>
internal sealed class UiLanguage : IDisposable
{
    public UiLanguage(string language) => LocalizationManager.Instance.Initialize(language);

    public void Dispose() => LocalizationManager.Instance.Initialize("en");
}
