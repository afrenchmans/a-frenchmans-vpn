using VpnClient.Core.Models;

namespace VpnClient.Core.Checking;

/// <summary>
/// Picks a short list of already verified servers to try when the server selected by the user
/// fails a real connection verification. Servers whose latest check actually carried HTTP 204
/// traffic through the proxy are preferred; servers that recently succeeded in history are kept
/// as a lower-priority reserve so a stale failure row does not leave failover with nothing to
/// try. Fresher, same-country, same-protocol and more recently verified matches rank higher so
/// failover stays close to the user's choice without favoring old low-latency rows over recently
/// working ones. Every returned candidate is still live-probed before it is connected.
/// </summary>
public static class ConnectionFallbackPlanner
{
    public const int DefaultMaxCandidates = 4;

    public static readonly TimeSpan DefaultFreshnessWindow = TimeSpan.FromHours(2);

    public static readonly TimeSpan DefaultHistoryWindow = TimeSpan.FromDays(7);

    public static IReadOnlyList<ServerConfig> SelectCandidates(
        ServerConfig failedServer,
        IEnumerable<ServerConfig> servers,
        IReadOnlyDictionary<string, CheckResult> latestChecks,
        DateTimeOffset now,
        int maxCandidates = DefaultMaxCandidates,
        TimeSpan? freshnessWindow = null,
        TimeSpan? historyWindow = null)
    {
        ArgumentNullException.ThrowIfNull(failedServer);
        ArgumentNullException.ThrowIfNull(servers);
        ArgumentNullException.ThrowIfNull(latestChecks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCandidates);

        var window = freshnessWindow ?? DefaultFreshnessWindow;
        if (window < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(freshnessWindow));
        }

        var history = historyWindow ?? DefaultHistoryWindow;
        if (history < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(historyWindow));
        }

        var preferredCountry = failedServer.Country?.Trim();
        var eligible = new List<Candidate>();
        foreach (var server in servers)
        {
            if (!server.IsEnabled
                || string.Equals(server.Id, failedServer.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var hasLatest = latestChecks.TryGetValue(server.Id, out var check);
            var latestVerified = hasLatest
                && check is not null
                && check.Success
                && check.ProxyHttp204Connected
                && check.HttpStatus == 204;

            var lastSuccessAt = latestVerified ? check!.CheckedAt : server.LastSuccessAt;
            var recentHistorySuccess = !latestVerified
                && server.LastSuccessAt is { } lastSuccess
                && now - lastSuccess <= history
                && (!hasLatest || check is null || check.CheckedAt < lastSuccess);
            if (!latestVerified && !recentHistorySuccess)
            {
                continue;
            }

            var fresh = now - lastSuccessAt!.Value <= window;
            var sameCountry = !string.IsNullOrWhiteSpace(preferredCountry)
                && string.Equals(server.Country?.Trim(), preferredCountry, StringComparison.OrdinalIgnoreCase);
            eligible.Add(new Candidate(
                server,
                latestVerified,
                fresh,
                sameCountry,
                server.Protocol == failedServer.Protocol,
                lastSuccessAt.Value,
                latestVerified
                    ? check!.LatencyMs ?? check.ProxyLatencyMs ?? int.MaxValue
                    : int.MaxValue));
        }

        return eligible
            .OrderByDescending(static item => item.LatestVerified)
            .ThenByDescending(static item => item.Fresh)
            .ThenByDescending(static item => item.SameCountry)
            .ThenByDescending(static item => item.SameProtocol)
            .ThenByDescending(static item => item.LastSuccessAt)
            .ThenByDescending(static item => item.Server.IsFavorite)
            .ThenBy(static item => item.LatencyMs)
            .ThenBy(static item => item.Server.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static item => item.Server.Id, StringComparer.Ordinal)
            .Take(maxCandidates)
            .Select(static item => item.Server)
            .ToList();
    }

    private sealed record Candidate(
        ServerConfig Server,
        bool LatestVerified,
        bool Fresh,
        bool SameCountry,
        bool SameProtocol,
        DateTimeOffset LastSuccessAt,
        int LatencyMs);
}
