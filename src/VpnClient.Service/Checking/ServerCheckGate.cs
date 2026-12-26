namespace VpnClient.Service.Checking;

/// <summary>
/// Serializes server check batches so manual checks and the background auto-checker
/// do not start overlapping sing-box probe process groups. Foreground (user-initiated)
/// operations are granted the gate before queued background auto-check batches, so a
/// manual check never waits behind the rest of a long auto-check cycle.
/// </summary>
public sealed class ServerCheckGate : IDisposable
{
    private readonly object _sync = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private bool _held;
    private bool _disposed;

    public Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(operation, highPriority: false, cancellationToken);

    /// <summary>Runs a user-initiated operation ahead of queued background auto-checks.</summary>
    public Task<T> RunForegroundAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(operation, highPriority: true, cancellationToken);

    private async Task<T> RunCoreAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        bool highPriority,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await AcquireAsync(highPriority, cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    private async Task AcquireAsync(bool highPriority, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var waiter = new Waiter(highPriority);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            InsertLocked(waiter);
            GrantNextLocked();
        }

        try
        {
            await waiter.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var release = false;
            lock (_sync)
            {
                if (!waiter.Granted)
                {
                    _waiters.Remove(waiter);
                }
                else
                {
                    // Granted concurrently with cancellation: hand the slot to the next waiter.
                    release = true;
                }
            }

            if (release)
            {
                Release();
            }

            throw;
        }
    }

    private void InsertLocked(Waiter waiter)
    {
        if (!waiter.HighPriority)
        {
            _waiters.AddLast(waiter);
            return;
        }

        var node = _waiters.First;
        while (node is not null && node.Value.HighPriority)
        {
            node = node.Next;
        }

        if (node is null)
        {
            _waiters.AddLast(waiter);
        }
        else
        {
            _waiters.AddBefore(node, waiter);
        }
    }

    private void GrantNextLocked()
    {
        if (_held || _waiters.First is null)
        {
            return;
        }

        var next = _waiters.First.Value;
        _waiters.RemoveFirst();
        _held = true;
        next.Granted = true;
        next.Completion.TrySetResult(true);
    }

    private void Release()
    {
        lock (_sync)
        {
            _held = false;
            GrantNextLocked();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            while (_waiters.First is { } node)
            {
                _waiters.RemoveFirst();
                node.Value.Completion.TrySetException(new ObjectDisposedException(nameof(ServerCheckGate)));
            }
        }
    }

    private sealed class Waiter(bool highPriority)
    {
        public bool HighPriority { get; } = highPriority;

        public bool Granted { get; set; }

        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
