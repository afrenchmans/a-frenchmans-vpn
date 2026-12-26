namespace VpnClient.Contracts;

/// <summary>
/// Raised when the service does not finish an IPC request within its allotted timeout.
/// Kept separate from <see cref="OperationCanceledException"/> so callers can distinguish
/// a real user cancellation from a transport timeout.
/// </summary>
public sealed class IpcTimeoutException : TimeoutException
{
    public IpcTimeoutException(string command, TimeSpan timeout)
        : base($"IPC command '{command}' timed out after {FormatTimeout(timeout)}.")
    {
        Command = command;
        Timeout = timeout;
    }

    public string Command { get; }

    public TimeSpan Timeout { get; }

    private static string FormatTimeout(TimeSpan timeout) =>
        timeout.TotalSeconds >= 1 ? $"{timeout.TotalSeconds:0.#}s" : $"{timeout.TotalMilliseconds:0}ms";
}
