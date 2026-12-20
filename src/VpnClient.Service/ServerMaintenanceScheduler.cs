using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VpnClient.Service;

/// <summary>
/// Runs <see cref="ServerMaintenanceService"/> once at startup (after a short delay)
/// and then every configured interval.
/// </summary>
public sealed partial class ServerMaintenanceScheduler(
    ServerMaintenanceService maintenance,
    ServerMaintenanceOptions options,
    ILogger<ServerMaintenanceScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            return;
        }

        try
        {
            await Task.Delay(options.StartupDelay, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await maintenance.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogCycleFailed(logger, ex.GetType().Name);
                }

                await Task.Delay(options.Interval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal service shutdown.
        }
    }

    [LoggerMessage(EventId = 1202, Level = LogLevel.Warning, Message = "Server maintenance cycle failed: {ErrorType}")]
    private static partial void LogCycleFailed(ILogger logger, string errorType);
}
