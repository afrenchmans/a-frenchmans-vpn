using VpnClient.Core.Models;

namespace VpnClient.Core.Persistence;

public sealed record ServerFilter
{
    public ServerProtocol? Protocol { get; init; }

    public string? Country { get; init; }

    public bool FavoritesOnly { get; init; }

    public bool? Enabled { get; init; }

    public string? SourceId { get; init; }

    public string? Search { get; init; }
}

public interface IServerRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task UpsertSourceAsync(ServerSource source, CancellationToken cancellationToken = default);

    Task<ServerSource?> GetSourceAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ServerSource>> ListSourcesAsync(CancellationToken cancellationToken = default);

    Task<bool> RemoveSourceAsync(string id, bool removeServers = false, CancellationToken cancellationToken = default);

    Task UpsertServersAsync(IEnumerable<ServerConfig> servers, CancellationToken cancellationToken = default);

    Task<ServerConfig?> GetServerAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ServerConfig>> ListServersAsync(ServerFilter? filter = null, CancellationToken cancellationToken = default);

    Task<bool> RemoveServerAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> RemoveServersAsync(
        IReadOnlyCollection<string> ids,
        bool keepFavorites = true,
        bool keepManual = true,
        CancellationToken cancellationToken = default);

    Task<bool> SetFavoriteAsync(string id, bool isFavorite, CancellationToken cancellationToken = default);

    Task<int> RemoveStaleAsync(
        DateTimeOffset olderThan,
        bool keepFavorites = true,
        bool keepManual = true,
        CancellationToken cancellationToken = default);
}
