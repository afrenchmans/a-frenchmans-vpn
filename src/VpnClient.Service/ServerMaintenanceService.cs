using Microsoft.Extensions.Logging;
using VpnClient.Core.Persistence;

namespace VpnClient.Service;

public sealed record ServerMaintenanceResult
{
    public int PrunedChecks { get; init; }

    public int RemovedServers { get; init; }
}

/// <summary>
/// One maintenance pass: prunes old check history and removes source servers that have
/// not been seen for the configured retention period.
/// </summary>
public sealed partial class ServerMaintenanceService(
    IServerRepository serverRepository,
    IServerCheckRepository checkRepository,
    ServerMaintenanceOptions options,
    ILogger<ServerMaintenanceService> logger)
{
    public async Task<ServerMaintenanceResult> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        await serverRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await checkRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        var prunedChecks = await checkRepository
            .PruneHistoryAsync(now - options.CheckHistoryRetention, cancellationToken)
            .ConfigureAwait(false);
        var removedServers = await serverRepository
            .RemoveStaleAsync(
                now - options.ServerRetention,
                options.KeepFavorites,
                options.KeepManual,
                cancellationToken)
            .ConfigureAwait(false);

        LogCompleted(logger, prunedChecks, removedServers);
        return new ServerMaintenanceResult
        {
            PrunedChecks = prunedChecks,
            RemovedServers = removedServers,
        };
    }

    [LoggerMessage(EventId = 1201, Level = LogLevel.Information, Message = "Server maintenance removed {PrunedChecks} old check(s) and {RemovedServers} stale server(s).")]
    private static partial void LogCompleted(ILogger logger, int prunedChecks, int removedServers);
}
