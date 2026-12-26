using VpnClient.Core.Checking;
using VpnClient.Core.Persistence;

namespace VpnClient.Service.Checking;

/// <summary>
/// Runs one background check cycle: picks stale enabled servers, checks them in
/// bounded batches through the shared check gate, and persists every result.
/// </summary>
public sealed class ServerAutoCheckService(
    IServerRepository serverRepository,
    IServerCheckRepository checkRepository,
    IServerChecker serverChecker,
    ServerCheckGate checkGate,
    ServerAutoCheckOptions options)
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
            checkedCount += results.Count;
            BatchCompleted?.Invoke(this, results);

            if (options.BatchDelay > TimeSpan.Zero)
            {
                await Task.Delay(options.BatchDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        return checkedCount;
    }
}
