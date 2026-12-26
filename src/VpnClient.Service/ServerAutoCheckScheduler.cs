using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.Service.Checking;
using VpnClient.Service.Connection;

namespace VpnClient.Service;

public sealed partial class ServerAutoCheckScheduler(
    ServerAutoCheckService autoCheck,
    ConnectionManager connectionManager,
    ServerAutoCheckOptions options,
    ILogger<ServerAutoCheckScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            return;
        }

        autoCheck.BatchCompleted += OnBatchCompleted;
        try
        {
            await Task.Delay(options.StartupDelay, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Keep checking the pool in the background while the tunnel is connected too:
                    // the working pool is rechecked every SuccessRecheckInterval so servers that
                    // died are moved to the bottom of the list promptly. Only the short
                    // Connecting/Reconnecting transitions pause new batches.
                    var checkedCount = await autoCheck.CheckDueServersAsync(
                        () => connectionManager.Status.State is not (TunnelState.Connecting or TunnelState.Reconnecting),
                        stoppingToken).ConfigureAwait(false);
                    if (checkedCount > 0)
                    {
                        LogChecked(logger, checkedCount);
                        connectionManager.NotifyServersUpdated();
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogCycleFailed(logger, ex.GetType().Name);
                }

                await Task.Delay(options.PollInterval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal service shutdown.
        }
        finally
        {
            autoCheck.BatchCompleted -= OnBatchCompleted;
        }
    }

    private static readonly TimeSpan ServersUpdateInterval = TimeSpan.FromMinutes(5);

    private DateTimeOffset _lastServersUpdate = DateTimeOffset.MinValue;

    private void OnBatchCompleted(object? sender, IReadOnlyList<CheckResult> results)
    {
        // Push every finished batch to UI clients so the list re-sorts live (failed servers sink
        // to the bottom) instead of waiting for the end of a cycle that can take minutes.
        connectionManager.PublishAutoCheckedServers(results);

        var now = DateTimeOffset.UtcNow;
        if (now - _lastServersUpdate < ServersUpdateInterval)
        {
            return;
        }

        _lastServersUpdate = now;
        connectionManager.NotifyServersUpdated();
    }

    [LoggerMessage(EventId = 1101, Level = LogLevel.Information, Message = "Automatic server check completed for {Count} server(s).")]
    private static partial void LogChecked(ILogger logger, int count);

    [LoggerMessage(EventId = 1102, Level = LogLevel.Warning, Message = "Automatic server check cycle failed: {ErrorType}")]
    private static partial void LogCycleFailed(ILogger logger, string errorType);
}
