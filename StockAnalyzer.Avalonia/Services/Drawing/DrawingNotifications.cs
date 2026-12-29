using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace StockAnalyzer.Avalonia.Services.Drawing;

/// <summary>Observers cannot veto a completed state change or prevent later observers from running.</summary>
internal static class DrawingNotifications
{
    internal static void Publish(EventHandler? handlers, object sender, [CallerMemberName] string origin = "")
    {
        if (handlers == null) return;
        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try { handler(sender, EventArgs.Empty); }
            catch (Exception ex) { Trace.TraceError($"Drawing observer failed in {origin}: {ex}"); }
        }
    }

    internal static void Publish<T>(EventHandler<T>? handlers, object sender, T state, [CallerMemberName] string origin = "")
    {
        if (handlers == null) return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList())
        {
            try { handler(sender, state); }
            catch (Exception ex) { Trace.TraceError($"Drawing observer failed in {origin}: {ex}"); }
        }
    }
}
