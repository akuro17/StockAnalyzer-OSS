using System;
using CoreSankey = StockAnalyzer.Core.Analysis.Sankey;

namespace StockAnalyzer.Avalonia.Views.Controls;

/// <summary>
/// Compatibility forwarding wrapper delegating to <see cref="CoreSankey.SankeyLayoutWorkspace"/>.
/// </summary>
public sealed class SankeyLayoutWorkspace : IDisposable
{
    internal readonly CoreSankey.SankeyLayoutWorkspace Inner = new();

    public bool IsDisposed => Inner.IsDisposed;
    public bool IsBusy => Inner.IsBusy;

    public void Dispose() => Inner.Dispose();
}
