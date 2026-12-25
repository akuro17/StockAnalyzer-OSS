using System;
using System.Reflection;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.TestHelpers;

/// <summary>
/// Isolates Avalonia Skia rendering tests inside an <c>AvaloniaLocator.EnterScope()</c> block
/// and rebinds both <see cref="FontManager"/> and <see cref="TextShaper"/> to the Skia backends
/// so earlier headless tests cannot leak <c>HeadlessGlyphRunStub</c> caches into Skia rendering.
/// </summary>
internal sealed class SkiaHeadlessRenderScope : IDisposable
{
    private readonly IDisposable _scope;
    private readonly IDisposable? _fontManagerDisposable;

    private SkiaHeadlessRenderScope(IDisposable scope, IDisposable? fontManagerDisposable)
    {
        _scope = scope;
        _fontManagerDisposable = fontManagerDisposable;
    }

    public static SkiaHeadlessRenderScope Enter()
    {
        var locatorType = typeof(AvaloniaLocator);
        var enterScope = locatorType.GetMethod("EnterScope", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(enterScope);
        var scope = Assert.IsAssignableFrom<IDisposable>(enterScope.Invoke(null, null));

        try
        {
            global::Avalonia.Skia.SkiaPlatform.Initialize();
            var locator = locatorType.GetProperty("CurrentMutable")!.GetValue(null);
            var getService = locatorType.GetMethod("GetService")!;
            var bindToSelf = locatorType.GetMethod("BindToSelf")!;

            var fontBackendType = typeof(FontManager).Assembly.GetType("Avalonia.Platform.IFontManagerImpl", throwOnError: true)!;
            var fontBackend = getService.Invoke(locator, [fontBackendType]);
            var fontManager = Assert.IsType<FontManager>(Activator.CreateInstance(typeof(FontManager), [fontBackend]));
            bindToSelf.MakeGenericMethod(typeof(FontManager)).Invoke(locator, [fontManager]);

            var shaperBackendType = typeof(TextShaper).Assembly.GetType("Avalonia.Platform.ITextShaperImpl", throwOnError: true)!;
            var shaperBackend = getService.Invoke(locator, [shaperBackendType]);
            var textShaper = Assert.IsType<TextShaper>(Activator.CreateInstance(
                typeof(TextShaper),
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                binder: null,
                args: [shaperBackend],
                culture: null));
            bindToSelf.MakeGenericMethod(typeof(TextShaper)).Invoke(locator, [textShaper]);

            return new SkiaHeadlessRenderScope(scope, fontManager as IDisposable);
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _fontManagerDisposable?.Dispose();
        _scope.Dispose();
    }
}
