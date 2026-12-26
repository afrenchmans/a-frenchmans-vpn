using VpnClient.Core.Models;

namespace VpnClient.Core.Checking;

/// <summary>
/// Selects servers for a background check cycle. Never-checked servers go first, then due
/// working servers (their latest check succeeded) and only then due failed servers, so the
/// working pool at the top of the list stays fresh instead of being starved by the much larger
/// pool of dead public servers. Within a tier the least recently checked server goes first.
/// Recently successful servers are skipped for <see cref="ServerAutoCheckOptions.SuccessRecheckInterval"/>;
/// failed servers are retried after <see cref="ServerAutoCheckOptions.FailureRecheckInterval"/>.
/// </summary>
public static class ServerAutoCheckPlanner
{
    public static IReadOnlyList<ServerConfig> SelectDueServers(
        IEnumerable<ServerConfig> servers,
        DateTimeOffset now,
        ServerAutoCheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(servers);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        return servers
            .Where(static server => server.IsEnabled)
            .Where(server => IsDue(server, now, options))
            .OrderBy(static server => Priority(server))
            .ThenBy(static server => server.LastCheckedAt ?? DateTimeOffset.MinValue)
            .ThenBy(static server => server.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static server => server.Id, StringComparer.Ordinal)
            .Take(options.MaxChecksPerCycle)
            .ToList();
    }

    public static bool IsDue(ServerConfig server, DateTimeOffset now, ServerAutoCheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(options);

        if (server.LastCheckedAt is null)
        {
            return true;
        }

        var interval = LastCheckSucceeded(server)
            ? options.SuccessRecheckInterval
            : options.FailureRecheckInterval;
        return now - server.LastCheckedAt.Value >= interval;
    }

    private static bool LastCheckSucceeded(ServerConfig server) =>
        server.LastSuccessAt is not null
        && server.LastSuccessAt.Value >= server.LastCheckedAt!.Value;

    private static int Priority(ServerConfig server)
    {
        if (server.LastCheckedAt is null)
        {
            return 0;
        }

        return LastCheckSucceeded(server) ? 1 : 2;
    }
}
