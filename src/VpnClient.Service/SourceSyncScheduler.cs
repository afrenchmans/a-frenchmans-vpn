using Microsoft.Extensions.Logging;
using VpnClient.Core.Persistence;
using VpnClient.Core.Sources;
using VpnClient.Service.Connection;

namespace VpnClient.Service;

public sealed partial class SourceSyncScheduler(
    SourceSyncService sourceSync,
    IServerRepository repository,
    ConnectionManager connectionManager,
    ILogger<SourceSyncScheduler> logger) : BackgroundService
{
    private readonly PeriodicTimer _timer = new(TimeSpan.FromMinutes(1));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await repository.InitializeAsync(stoppingToken).ConfigureAwait(false);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var refreshed = await sourceSync.RefreshDueSourcesAsync(stoppingToken).ConfigureAwait(false);
                    if (refreshed > 0)
                    {
                        connectionManager.NotifySourcesUpdated();
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogRefreshCycleFailed(logger, ex.GetType().Name);
                }

                if (!await _timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal service shutdown.
        }
        finally
        {
            _timer.Dispose();
        }
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Error, Message = "Source refresh cycle failed: {ErrorType}")]
    private static partial void LogRefreshCycleFailed(ILogger logger, string errorType);
}
