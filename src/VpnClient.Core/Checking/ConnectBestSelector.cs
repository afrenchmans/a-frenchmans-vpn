using VpnClient.Core.Models;
using VpnClient.Core.Persistence;

namespace VpnClient.Core.Checking;

public sealed record ConnectBestFilter
{
    public ServerProtocol? Protocol { get; init; }

    public string? Country { get; init; }

    public bool FavoritesOnly { get; init; }

    public bool OnlyEnabled { get; init; } = true;

    public string? SourceId { get; init; }
}

public sealed record RankedServer
{
    public required ServerConfig Server { get; init; }

    public required ServerRating Rating { get; init; }
}

public sealed record ConnectBestResult
{
    public ServerConfig? BestServer { get; init; }

    public IReadOnlyList<RankedServer> Ranked { get; init; } = [];

    public IReadOnlyList<RankedServer> FailoverOrder { get; init; } = [];

    public IReadOnlyList<CheckResult> LatestChecks { get; init; } = [];

    /// <summary>True when no fresh reachable server existed and the best stale candidate was returned.</summary>
    public bool UsedStaleData { get; init; }

    public bool HasWorkingServer => BestServer is not null;
}

public sealed class ConnectBestSelector
{
    private readonly IServerRepository _serverRepository;
    private readonly IServerCheckRepository _checkRepository;
    private readonly IServerChecker _checker;
    private readonly ServerRatingOptions _ratingOptions;

    public ConnectBestSelector(
        IServerRepository serverRepository,
        IServerCheckRepository checkRepository,
        IServerChecker checker,
        ServerRatingOptions? ratingOptions = null)
    {
        ArgumentNullException.ThrowIfNull(serverRepository);
        ArgumentNullException.ThrowIfNull(checkRepository);
        ArgumentNullException.ThrowIfNull(checker);
        _serverRepository = serverRepository;
        _checkRepository = checkRepository;
        _checker = checker;
        _ratingOptions = ratingOptions ?? new ServerRatingOptions();
        _ratingOptions.Validate();
    }

    public async Task<ConnectBestResult> FindBestAsync(
        ConnectBestFilter? filter = null,
        bool checkServers = true,
        CancellationToken cancellationToken = default)
    {
        await _serverRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await _checkRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);

        var requestedFilter = filter ?? new ConnectBestFilter();
        var servers = await _serverRepository.ListServersAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var candidates = ApplyFilter(servers, requestedFilter).ToList();
        if (candidates.Count == 0)
        {
            return new ConnectBestResult();
        }

        IReadOnlyList<CheckResult> latestChecks = [];
        if (checkServers)
        {
            var serversToCheck = OrderForLiveCheck(candidates)
                .Take(_ratingOptions.MaxServersToCheck)
                .ToList();
            using var liveCheckCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            liveCheckCts.CancelAfter(_ratingOptions.LiveCheckBudget);
            try
            {
                var results = await _checker.CheckManyAsync(serversToCheck, liveCheckCts.Token).ConfigureAwait(false);
                await _checkRepository.AddResultsAsync(results, cancellationToken).ConfigureAwait(false);
                latestChecks = results;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Probe budget elapsed: rank with the cached history we already have instead of
                // keeping the connect request open behind slow public servers.
                latestChecks = [];
            }
        }

        var serverIds = candidates.Select(static server => server.Id).ToArray();
        var histories = await _checkRepository.GetRecentResultsForServersAsync(
            serverIds,
            _ratingOptions.HistoryWindow,
            cancellationToken).ConfigureAwait(false);
        var ratings = new Dictionary<string, ServerRating>(StringComparer.OrdinalIgnoreCase);
        foreach (var server in candidates)
        {
            histories.TryGetValue(server.Id, out var history);
            ratings[server.Id] = ServerRatingCalculator.Calculate(server, history ?? Array.Empty<CheckResult>(), _ratingOptions);
        }

        var rankedServers = ServerRatingCalculator.OrderByScore(candidates, ratings);
        var ranked = rankedServers
            .Select(server => new RankedServer { Server = server, Rating = ratings[server.Id] })
            .ToList();

        // A server whose newest check failed must not be selected as best even if older
        // history contains successes; working servers are kept first for failover.
        // Fresh working servers come before stale working servers, and stale data is only
        // used as a fallback when nothing fresher is available.
        var reachable = ranked.Where(static item => item.Rating.IsReachable).ToList();
        var freshReachable = reachable.Where(static item => !item.Rating.IsStale).ToList();
        var staleReachable = reachable.Where(static item => item.Rating.IsStale).ToList();
        var unreachable = ranked.Where(static item => !item.Rating.IsReachable).ToList();
        var failoverOrder = freshReachable.Concat(staleReachable).Concat(unreachable).ToList();
        var best = freshReachable.FirstOrDefault()?.Server ?? staleReachable.FirstOrDefault()?.Server;

        return new ConnectBestResult
        {
            BestServer = best,
            Ranked = ranked,
            FailoverOrder = failoverOrder,
            LatestChecks = latestChecks,
            UsedStaleData = best is not null && freshReachable.Count == 0,
        };
    }

    private static IEnumerable<ServerConfig> ApplyFilter(IEnumerable<ServerConfig> servers, ConnectBestFilter filter)
    {
        var query = servers;
        if (filter.OnlyEnabled)
        {
            query = query.Where(static server => server.IsEnabled);
        }

        if (filter.Protocol is not null)
        {
            query = query.Where(server => server.Protocol == filter.Protocol);
        }

        if (!string.IsNullOrWhiteSpace(filter.Country))
        {
            query = query.Where(server => string.Equals(server.Country, filter.Country, StringComparison.OrdinalIgnoreCase));
        }

        if (filter.FavoritesOnly)
        {
            query = query.Where(static server => server.IsFavorite);
        }

        if (!string.IsNullOrWhiteSpace(filter.SourceId))
        {
            query = query.Where(server => server.SourceId == filter.SourceId);
        }

        return query;
    }

    /// <summary>
    /// Live checks are expensive (each probe starts its own sing-box), so only the most
    /// promising candidates are probed: favorites, then recently verified servers,
    /// then the most recently checked ones. A server with a recent failure has an older
    /// LastSuccessAt and therefore ranks below currently working servers.
    /// </summary>
    private static IEnumerable<ServerConfig> OrderForLiveCheck(IEnumerable<ServerConfig> servers)
    {
        return servers
            .OrderByDescending(static server => server.IsFavorite)
            .ThenByDescending(static server => server.LastSuccessAt ?? DateTimeOffset.MinValue)
            .ThenByDescending(static server => server.LastCheckedAt ?? DateTimeOffset.MinValue)
            .ThenBy(static server => server.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static server => server.Id, StringComparer.Ordinal);
    }
}
