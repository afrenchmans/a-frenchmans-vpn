using System.Text.Json;
using VpnClient.Contracts;

namespace VpnClient.UI.Services;

/// <summary>
/// Transport abstraction over the service named pipe so view models can be unit-tested
/// without a running service.
/// </summary>
public interface IIpcService : IDisposable
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068:CancellationToken parameters must come last", Justification = "Optional timeout keeps existing cancellationToken call sites source-compatible.")]
    Task<IpcResponse> SendRawAsync(
        string command,
        JsonElement payload = default,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068:CancellationToken parameters must come last", Justification = "Optional timeout keeps existing cancellationToken call sites source-compatible.")]
    Task SendAsync(
        string command,
        object? payload = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068:CancellationToken parameters must come last", Justification = "Optional timeout keeps existing cancellationToken call sites source-compatible.")]
    Task<T?> SendAsync<T>(
        string command,
        object? payload = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null);
}
