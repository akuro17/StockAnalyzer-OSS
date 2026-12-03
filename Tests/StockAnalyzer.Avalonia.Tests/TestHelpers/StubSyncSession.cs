using System;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels;

namespace StockAnalyzer.Avalonia.Tests.TestHelpers;

/// <summary>A multi-sync progress session without a window: it builds its view model on first use and shows nothing.</summary>
internal sealed class StubSyncSession : IMultiSyncProgressSession
{
    private readonly Func<MultiSyncProgressViewModel> _create;
    private MultiSyncProgressViewModel? _viewModel;

    public StubSyncSession(Func<MultiSyncProgressViewModel> create) => _create = create;

    public MultiSyncProgressViewModel ViewModel => _viewModel ??= _create();

    public void Show(object? owner = null) { }

    public void Close() { }

    public void Dispose() { }
}
