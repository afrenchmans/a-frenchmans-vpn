using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using VpnClient.Contracts;
using VpnClient.Core.Security;
using VpnClient.Service.Connection;

using IpcContracts = VpnClient.Contracts.Ipc;

namespace VpnClient.Service.Ipc;

public sealed record PipeSecurityOptions
{
    public string[] AllowedUserSids { get; init; } = [];
}

public sealed partial class IpcServer(
    ConnectionManager connectionManager,
    PipeSecurityOptions pipeSecurityOptions,
    ILogger<IpcServer> logger) : BackgroundService
{
    private static readonly HashSet<string> AllowedCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        IpcCommands.Hello,
        IpcCommands.Ping,
        IpcCommands.GetStatus,
        IpcCommands.Connect,
        IpcCommands.ConnectBest,
        IpcCommands.ConnectServer,
        IpcCommands.Disconnect,
        IpcCommands.Reconnect,
        IpcCommands.ListServers,
        IpcCommands.GetServer,
        IpcCommands.CheckServer,
        IpcCommands.CheckAllServers,
        IpcCommands.AddManualServer,
        IpcCommands.RemoveServer,
        IpcCommands.SetFavorite,
        IpcCommands.ListSources,
        IpcCommands.AddSource,
        IpcCommands.RemoveSource,
        IpcCommands.RefreshSource,
        IpcCommands.RefreshAllSources,
        IpcCommands.GetLogs,
        IpcCommands.SetConnectionMode,
        IpcCommands.GetSplitTunneling,
        IpcCommands.SetSplitTunnelingEnabled,
        IpcCommands.ListSplitTunnelProfiles,
        IpcCommands.GetSplitTunnelProfile,
        IpcCommands.CreateSplitTunnelProfile,
        IpcCommands.UpdateSplitTunnelProfile,
        IpcCommands.SaveSplitTunnelProfile,
        IpcCommands.DeleteSplitTunnelProfile,
        IpcCommands.CloneSplitTunnelProfile,
        IpcCommands.SetSplitTunnelMode,
        IpcCommands.SetSplitTunnelProfile,
        IpcCommands.AddAppRule,
        IpcCommands.RemoveAppRule,
        IpcCommands.AddManualApp,
        IpcCommands.AddDomainRule,
        IpcCommands.AddIpRule,
        IpcCommands.RemoveDomainRule,
        IpcCommands.RemoveIpRule,
        IpcCommands.SetLanBypass,
        IpcCommands.ReloadSplitTunnel,
        IpcCommands.SetServiceRouting,
        IpcCommands.ListRunningApps,
        IpcCommands.ListInstalledApps,
        IpcCommands.SetRenderOptions,
        IpcCommands.SetKillSwitch,
        IpcCommands.GetRuntimeHealth,
        IpcCommands.SetRuntimeHealth,
    };

    private readonly SemaphoreSlim _connectionSlots = new(16, 16);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var activeHandlers = new List<Task>();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var pipe = CreatePipeServer();
                try
                {
                    await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                await _connectionSlots.WaitAsync(stoppingToken).ConfigureAwait(false);
                var handler = HandleConnectionAsync(pipe, stoppingToken);
                activeHandlers.Add(handler);
                activeHandlers.RemoveAll(static task => task.IsCompleted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LogServerCycleFailed(logger, ex.GetType().Name);
                await Task.Delay(100, stoppingToken).ConfigureAwait(false);
            }
        }

        try
        {
            await Task.WhenAll(activeHandlers).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    [SupportedOSPlatform("windows")]
    private NamedPipeServerStream CreatePipeServer()
    {
        var security = PipeSecurityFactory.CreateRestricted(pipeSecurityOptions.AllowedUserSids);
        return WindowsPipeFactory.Create(
            pipeName: IpcContracts.PipeName,
            direction: PipeDirection.InOut,
            pipeSecurity: security,
            inBufferSize: 64 * 1024,
            outBufferSize: 64 * 1024);
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        try
        {
            await using (pipe.ConfigureAwait(false))
            {
                string requestId = string.Empty;
                using var monitorCts = new CancellationTokenSource();
                using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task? disconnectMonitor = null;
                try
                {
                    var request = await PipeFraming.ReadMessageAsync<IpcRequest>(pipe, cancellationToken).ConfigureAwait(false);
                    if (request is null)
                    {
                        return;
                    }

                    requestId = string.IsNullOrWhiteSpace(request.Id) ? Guid.NewGuid().ToString("N") : request.Id[..Math.Min(request.Id.Length, 128)];
                    if (!PipeClientVerifier.IsAuthorizedLocalClient(pipe, pipeSecurityOptions.AllowedUserSids))
                    {
                        await WriteFailureAsync(pipe, requestId, nameof(TunnelFailureKind.Unauthorized), "Unauthorized named-pipe client.", cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    if (request.ProtocolVersion != IpcContracts.ProtocolVersion)
                    {
                        await WriteFailureAsync(pipe, requestId, nameof(TunnelFailureKind.InvalidRequest), "Unsupported IPC protocol version.", cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(request.Command) || !AllowedCommands.Contains(request.Command))
                    {
                        await WriteFailureAsync(pipe, requestId, nameof(TunnelFailureKind.InvalidRequest), "Unknown or disallowed command.", cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    // Since the client waits for a single response on this pipe, a pending read only
                    // completes when the client disconnects or cancels. Propagate that as cancellation
                    // so long checks/connects stop holding the check gate or a tunnel slot.
                    disconnectMonitor = MonitorClientDisconnectAsync(pipe, operationCts, monitorCts.Token);
                    var response = await connectionManager.ExecuteAsync(request with { Id = requestId }, operationCts.Token).ConfigureAwait(false);
                    await PipeFraming.WriteMessageAsync(pipe, response, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && operationCts.IsCancellationRequested)
                {
                    // The client disconnected or canceled the request; nothing left to answer.
                }
                catch (Exception ex) when (operationCts.IsCancellationRequested && (ex is IOException or ObjectDisposedException or InvalidOperationException))
                {
                    // The client canceled and closed the pipe while the response was being written.
                }
                catch (Exception ex)
                {
                    LogConnectionFailed(logger, ex.GetType().Name);
                    try
                    {
                        await WriteFailureAsync(
                            pipe,
                            requestId,
                            nameof(TunnelFailureKind.Internal),
                            SensitiveDataSanitizer.Sanitize("IPC request failed. " + ex.GetType().Name),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Client disconnected.
                    }
                }
                finally
                {
                    monitorCts.Cancel();
                    if (disconnectMonitor is not null)
                    {
                        try
                        {
                            await disconnectMonitor.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Pipe disposal below completes any pending read.
                        }
                    }
                }
            }
        }
        finally
        {
            _connectionSlots.Release();
        }
    }

    private static async Task WriteFailureAsync(NamedPipeServerStream pipe, string id, string errorCode, string message, CancellationToken cancellationToken)
    {
        var response = IpcResponse.Failure(id, errorCode, SensitiveDataSanitizer.Sanitize(message));
        await PipeFraming.WriteMessageAsync(pipe, response, cancellationToken).ConfigureAwait(false);
    }

    private static async Task MonitorClientDisconnectAsync(
        NamedPipeServerStream pipe,
        CancellationTokenSource operationCts,
        CancellationToken monitorToken)
    {
        var buffer = new byte[1];
        try
        {
            while (!monitorToken.IsCancellationRequested)
            {
                var read = await pipe.ReadAsync(buffer.AsMemory(), monitorToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (monitorToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Pipe closed or broken before the response was delivered.
        }

        try
        {
            operationCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    [LoggerMessage(EventId = 3001, Level = LogLevel.Error, Message = "Named-pipe server cycle failed: {ErrorType}")]
    private static partial void LogServerCycleFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Warning, Message = "Named-pipe connection failed: {ErrorType}")]
    private static partial void LogConnectionFailed(ILogger logger, string errorType);
}

// Event stream uses the same restricted pipe ACL and per-client identity checks as commands.
public sealed partial class EventPipeServer(
    ConnectionManager connectionManager,
    PipeSecurityOptions pipeSecurityOptions,
    ILogger<EventPipeServer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                var security = PipeSecurityFactory.CreateRestricted(pipeSecurityOptions.AllowedUserSids);
                pipe = WindowsPipeFactory.Create(
                    pipeName: IpcContracts.EventPipeName,
                    direction: PipeDirection.Out,
                    pipeSecurity: security,
                    inBufferSize: 0,
                    outBufferSize: 64 * 1024);

                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                if (!PipeClientVerifier.IsAuthorizedLocalConnected(pipe))
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    pipe = null;
                    continue;
                }

                await StreamEventsAsync(pipe, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                if (pipe is not null)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                }

                break;
            }
            catch (Exception ex)
            {
                LogEventPipeFailed(logger, ex.GetType().Name);
                if (pipe is not null)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                }

                await Task.Delay(100, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task StreamEventsAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using var pipeDisposal = pipe.ConfigureAwait(false);
        var channel = Channel.CreateBounded<IpcEvent>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        void OnEvent(IpcEvent ipcEvent) => channel.Writer.TryWrite(ipcEvent);
        connectionManager.EventRaised += OnEvent;
        try
        {
            await foreach (var ipcEvent in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await PipeFraming.WriteMessageAsync(pipe, ipcEvent, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // Event client disconnected.
        }
        finally
        {
            connectionManager.EventRaised -= OnEvent;
            channel.Writer.TryComplete();
        }
    }

    [LoggerMessage(EventId = 3003, Level = LogLevel.Warning, Message = "Event pipe failed: {ErrorType}")]
    private static partial void LogEventPipeFailed(ILogger logger, string errorType);
}
