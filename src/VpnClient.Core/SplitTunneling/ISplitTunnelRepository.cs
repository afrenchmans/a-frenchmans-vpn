namespace VpnClient.Core.SplitTunneling;

public interface ISplitTunnelRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SplitTunnelProfile>> ListProfilesAsync(CancellationToken cancellationToken = default);

    Task<SplitTunnelProfile?> GetProfileAsync(string id, CancellationToken cancellationToken = default);

    Task<SplitTunnelProfile> SaveProfileAsync(SplitTunnelProfile profile, CancellationToken cancellationToken = default);

    Task<bool> DeleteProfileAsync(string id, CancellationToken cancellationToken = default);

    Task<SplitTunnelProfile> CloneProfileAsync(string sourceId, string newName, CancellationToken cancellationToken = default);

    Task<SplitTunnelProfile> GetActiveProfileAsync(CancellationToken cancellationToken = default);

    Task SetActiveProfileAsync(string profileId, CancellationToken cancellationToken = default);

    Task<bool> GetSplitTunnelingEnabledAsync(CancellationToken cancellationToken = default);

    Task SetSplitTunnelingEnabledAsync(bool enabled, CancellationToken cancellationToken = default);

    Task<SplitTunnelProfile> SetProfileEnabledAsync(string profileId, bool enabled, CancellationToken cancellationToken = default);

    Task<ServiceRoutingOptions> GetServiceRoutingAsync(CancellationToken cancellationToken = default);

    Task SetServiceRoutingAsync(ServiceRoutingOptions options, CancellationToken cancellationToken = default);
}
