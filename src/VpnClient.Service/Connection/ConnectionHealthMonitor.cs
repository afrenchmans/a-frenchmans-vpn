using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VpnClient.Service.Connection;

/// <summary>
/// Periodic background supervision for an established tunnel. Probing and recovery are performed
/// by <see cref="ConnectionManager"/> under its operation lock so a user connect/disconnect cannot
/// race an automatic failover.
/// </summary>
public sealed partial class ConnectionHealthMonitor(
    ConnectionManager connectionManager,
    ILogger<ConnectionHealthMonitor> logger) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await connectionManager.CleanupStaleSessionAsync(stoppingToken).ConfigureAwait(false);
                    await connectionManager.RunHealthCheckAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // A supervision failure must never stop the service or the tunnel.
                    LogHealthCycleFailed(logger, ex.GetType().Name);
                }

                await Task.Delay(connectionManager.RuntimeHealthProbeInterval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal service shutdown.
        }
    }

    [LoggerMessage(EventId = 3001, Level = LogLevel.Warning, Message = "Runtime tunnel health cycle failed: {ErrorType}")]
    private static partial void LogHealthCycleFailed(ILogger logger, string errorType);
}
