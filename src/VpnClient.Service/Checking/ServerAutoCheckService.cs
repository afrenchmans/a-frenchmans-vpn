using VpnClient.Core.Checking;
using VpnClient.Core.Persistence;

namespace VpnClient.Service.Checking;

/// <summary>
/// Runs one background check cycle: picks stale enabled servers, checks them in
/// bounded batches through the shared check gate, persists every result and removes
/// servers whose check failed (favorites and manual servers are kept by default).
/// </summary>
public sealed class ServerAutoCheckService(
    IServerRepository serverRepository,
    IServerCheckRepository checkRepository,
    IServerChecker serverChecker,
    ServerCheckGate checkGate,
    ServerAutoCheckOptions options,
    Func<IReadOnlyList<string>, CancellationToken, Task>? onFailedServersRemoved = null)
{
    /// <summary>Raised after a batch is checked and persisted; carries the batch results for live UI updates.</summary>
    public event EventHandler<IReadOnlyList<CheckResult>>? BatchCompleted;

    public async Task<int> CheckDueServersAsync(Func<bool> canContinue, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(canContinue);
        await serverRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await checkRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);

        var servers = await serverRepository
            .ListServersAsync(new ServerFilter { Enabled = true }, cancellationToken)
            .ConfigureAwait(false);
        var dueServers = ServerAutoCheckPlanner.SelectDueServers(servers, DateTimeOffset.UtcNow, options);

        var checkedCount = 0;
        foreach (var batch in dueServers.Chunk(options.BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!canContinue())
            {
                break;
            }

            var results = await checkGate
                .RunAsync(token => serverChecker.CheckManyAsync(batch, token), cancellationToken)
                .ConfigureAwait(false);
            await checkRepository.AddResultsAsync(results, cancellationToken).ConfigureAwait(false);
            var removedIds = await RemoveFailedServersAsync(results, cancellationToken).ConfigureAwait(false);
            checkedCount += results.Count;
            BatchCompleted?.Invoke(this, results);
            if (removedIds.Count > 0 && onFailedServersRemoved is not null)
            {
                await onFailedServersRemoved(removedIds, cancellationToken).ConfigureAwait(false);
            }

            if (options.BatchDelay > TimeSpan.Zero)
            {
                await Task.Delay(options.BatchDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        return checkedCount;
    }

    private async Task<IReadOnlyList<string>> RemoveFailedServersAsync(
        IReadOnlyList<CheckResult> results,
        CancellationToken cancellationToken)
    {
        if (!options.RemoveFailedServers)
        {
            return [];
        }

        var failedIds = results
            .Where(static result => !result.Success && result.FailureKind != CheckFailureKind.Canceled)
            .Select(static result => result.ServerId)
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (failedIds.Count == 0)
        {
            return [];
        }

        return await serverRepository
            .RemoveServersAsync(failedIds, options.KeepFavorites, options.KeepManual, cancellationToken)
            .ConfigureAwait(false);
    }
}
