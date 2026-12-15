using System.Collections.Concurrent;

namespace EtabsMcp.Application.Concurrency;

/// <summary>
/// Reference-counted single-flight coalescer. Concurrent callers sharing the same flight key
/// share a single underlying operation whose cancellation token is cancelled if and only if
/// all active subscribers cancel. Cancelling one subscriber releases only that subscriber
/// with <see cref="OperationCanceledException"/> without affecting independent subscribers.
/// </summary>
public sealed class SingleFlightCoalescer
{
    private readonly ConcurrentDictionary<string, FlightEntry> entries = new(StringComparer.Ordinal);

    public async Task<T> ExecuteAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FlightEntry entry;
        bool shouldStart;
        while (true)
        {
            entry = entries.GetOrAdd(key, _ => new FlightEntry());
            lock (entry.Sync)
            {
                if (entry.Closed)
                {
                    entries.TryRemove(KeyValuePair.Create(key, entry));
                    continue;
                }

                entry.ActiveCallers++;
                shouldStart = !entry.Started;
                if (shouldStart)
                {
                    entry.Started = true;
                }

                break;
            }
        }

        if (shouldStart)
        {
            _ = RunFlightAsync(key, entry, factory);
        }

        try
        {
            var result = await entry.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return (T)result!;
        }
        finally
        {
            var shouldCancel = false;
            lock (entry.Sync)
            {
                entry.ActiveCallers--;
                if (entry.ActiveCallers == 0 && !entry.Completed)
                {
                    entry.Closed = true;
                    entry.Cancelling = true;
                    shouldCancel = true;
                }
                else
                {
                    entry.TryDisposeCtsLocked();
                }
            }

            if (shouldCancel)
            {
                entries.TryRemove(KeyValuePair.Create(key, entry));
                try
                {
                    entry.SharedCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                finally
                {
                    lock (entry.Sync)
                    {
                        entry.Cancelling = false;
                        entry.TryDisposeCtsLocked();
                    }
                }
            }
        }
    }

    public void Clear() => entries.Clear();

    private async Task RunFlightAsync<T>(
        string key,
        FlightEntry entry,
        Func<CancellationToken, Task<T>> factory)
    {
        try
        {
            var value = await factory(entry.SharedCts.Token).ConfigureAwait(false);
            MarkCompleted(key, entry);
            entry.Completion.TrySetResult(value);
        }
        catch (OperationCanceledException) when (entry.SharedCts.IsCancellationRequested)
        {
            var cancelledToken = entry.SharedCts.Token;
            MarkCompleted(key, entry);
            entry.Completion.TrySetCanceled(cancelledToken);
        }
        catch (Exception exception)
        {
            MarkCompleted(key, entry);
            if (entry.Completion.TrySetException(exception))
            {
                // Observe exception on the TCS task so GC never raises UnobservedTaskException
                // if all subscribers cancelled before the factory faulted.
                _ = entry.Completion.Task.Exception;
            }
        }
    }

    private void MarkCompleted(string key, FlightEntry entry)
    {
        lock (entry.Sync)
        {
            entry.Completed = true;
            entry.Closed = true;
            entry.TryDisposeCtsLocked();
        }

        entries.TryRemove(KeyValuePair.Create(key, entry));
    }

    private sealed class FlightEntry
    {
        public object Sync { get; } = new();
        public CancellationTokenSource SharedCts { get; } = new();
        public TaskCompletionSource<object?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ActiveCallers;
        public bool Started;
        public bool Completed;
        public bool Closed;
        public bool Cancelling;
        private bool ctsDisposed;

        public void TryDisposeCtsLocked()
        {
            if (!ctsDisposed && Completed && ActiveCallers == 0 && !Cancelling)
            {
                ctsDisposed = true;
                SharedCts.Dispose();
            }
        }
    }
}
