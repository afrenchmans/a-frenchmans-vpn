using VpnClient.Core.Checking;

namespace VpnClient.Core.Persistence;

public interface IServerCheckRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task AddResultAsync(CheckResult result, CancellationToken cancellationToken = default);

    Task AddResultsAsync(IEnumerable<CheckResult> results, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CheckResult>> GetRecentResultsAsync(string serverId, int limit = 50, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, IReadOnlyList<CheckResult>>> GetRecentResultsForServersAsync(
        IReadOnlyCollection<string> serverIds,
        int limit = 50,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CheckResult>> GetLatestResultsAsync(CancellationToken cancellationToken = default);

    Task<int> PruneHistoryAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default);
}
