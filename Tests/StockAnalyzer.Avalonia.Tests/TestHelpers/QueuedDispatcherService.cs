using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Tests.TestHelpers;

/// <summary>
/// A dispatcher double that behaves like the UI dispatcher's queue: <see cref="Post(Action)"/> only enqueues, and work
/// runs (first in, first out, including work enqueued while draining) when a test calls <see cref="RunAll"/>.
/// Use it to prove behavior that depends on callback ordering, which <see cref="Services.SynchronousDispatcherService"/>
/// cannot show because it runs every callback immediately.
/// </summary>
internal sealed class QueuedDispatcherService : IDispatcherService
{
    private readonly ConcurrentQueue<Action> _queue = new();

    // Set false to exercise loaders that post their result from a worker thread.
    public bool HasAccess { get; init; } = true;

    public int PendingCount => _queue.Count;

    private int _drainThread;
    private TaskCompletionSource? _waiting;

    public void Post(Action action)
    {
        _queue.Enqueue(action);
        System.Threading.Interlocked.Exchange(ref _waiting, null)?.TrySetResult();
    }

    // One test consumer. Recheck the queue after registering to avoid a missed wake-up.
    public async Task RunUntilAsync(Task completion, TimeSpan timeout)
    {
        using var deadline = new System.Threading.CancellationTokenSource(timeout);
        while (!completion.IsCompleted)
        {
            deadline.Token.ThrowIfCancellationRequested();
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            System.Threading.Interlocked.Exchange(ref _waiting, signal);
            if (_queue.IsEmpty)
                await Task.WhenAny(signal.Task, completion).WaitAsync(deadline.Token);
            RunAll();
        }
        await completion;
    }

    public void Post<T>(Action<T> action, T state) => Post(() => action(state));

    /// <summary>Runs queued callbacks in order until the queue is empty.</summary>
    public void RunAll()
    {
        lock (_queue)
        {
            int previous = _drainThread;
            System.Threading.Volatile.Write(ref _drainThread, Environment.CurrentManagedThreadId);
            try
            {
                while (_queue.TryDequeue(out var action)) action();
            }
            finally { System.Threading.Volatile.Write(ref _drainThread, previous); }
        }
    }

    /// <summary>Drops queued callbacks without running them.</summary>
    public void Discard() => _queue.Clear();

    public Task PostAsync(Func<Task> action) => action();

    public Task PostAsync<TState>(Func<TState, Task> action, TState state) => action(state);

    public bool CheckAccess() => HasAccess || System.Threading.Volatile.Read(ref _drainThread) == Environment.CurrentManagedThreadId;

    public void VerifyAccess()
    {
        if (!CheckAccess()) throw new InvalidOperationException("Not on the dispatcher thread.");
    }
}
