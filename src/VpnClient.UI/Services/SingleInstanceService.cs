namespace VpnClient.UI.Services;

/// <summary>
/// Single instance per user. Mutex + EventWaitHandle: повторный запуск сигналит первому экземпляру restore/open.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private RegisteredWaitHandle? _registeredWait;
    private bool _disposed;

    public SingleInstanceService(string name = "VpnClient.UI.SingleInstance")
    {
        _mutex = new Mutex(initiallyOwned: true, name: name, createdNew: out var createdNew);
        IsFirstInstance = createdNew;
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
    }

    public bool IsFirstInstance { get; }

    public void RegisterRestore(Action restore)
    {
        ArgumentNullException.ThrowIfNull(restore);
        if (!IsFirstInstance)
        {
            return;
        }

        _registeredWait?.Unregister(null);
        _registeredWait = ThreadPool.RegisterWaitForSingleObject(
            _showEvent,
            static (state, _) =>
            {
                try
                {
                    ((Action)state!).Invoke();
                }
                catch
                {
                    // Restore не должен ронять процесс.
                }
            },
            restore,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public void SignalFirstInstance()
    {
        try
        {
            _showEvent.Set();
        }
        catch (ObjectDisposedException)
        {
            // Shutdown.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _registeredWait?.Unregister(null);
        _registeredWait = null;
        _showEvent.Dispose();

        if (IsFirstInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Mutex not owned.
            }
        }

        _mutex.Dispose();
    }
}
