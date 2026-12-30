using System.Text.Json;

namespace VpnClient.Contracts;

public static class Ipc
{
    public const int ProtocolVersion = 1;

    public const string PipeName = "VpnClient.Service";

    public const string EventPipeName = "VpnClient.Service.Events";

    public const string PipePath = @"\\.\pipe\" + PipeName;

    // The full ListServers response now exceeds 16 MB (36k+ summaries); keep headroom for growth.
    public const int MaxMessageBytes = 64 * 1024 * 1024;

    public const int RequestTimeoutMs = 30_000;

    /// <summary>Full server list builds in ~18 s on a 36k pool, so it gets a wider client timeout.</summary>
    public static readonly TimeSpan ServerListTimeout = TimeSpan.FromMinutes(2);
}

public static class IpcCommands
{
    public const string Hello = "Hello";
    public const string Ping = "Ping";
    public const string GetStatus = "GetStatus";
    public const string Connect = "Connect";
    public const string ConnectBest = "ConnectBest";
    public const string ConnectServer = "ConnectServer";
    public const string Disconnect = "Disconnect";
    public const string Reconnect = "Reconnect";
    public const string ListServers = "ListServers";
    public const string GetServer = "GetServer";
    public const string CheckServer = "CheckServer";
    public const string CheckAllServers = "CheckAllServers";
    public const string AddManualServer = "AddManualServer";
    public const string AddServer = "AddManualServer";
    public const string RemoveServer = "RemoveServer";
    public const string SetFavorite = "SetFavorite";
    public const string ListSources = "ListSources";
    public const string AddSource = "AddSource";
    public const string RemoveSource = "RemoveSource";
    public const string RefreshSource = "RefreshSource";
    public const string RefreshAllSources = "RefreshAllSources";
    public const string GetLogs = "GetLogs";
    public const string SetConnectionMode = "SetConnectionMode";

    public const string GetSplitTunneling = "GetSplitTunneling";
    public const string SetSplitTunnelingEnabled = "SetSplitTunnelingEnabled";
    public const string ListSplitTunnelProfiles = "ListSplitTunnelProfiles";
    public const string GetSplitTunnelProfile = "GetSplitTunnelProfile";
    public const string CreateSplitTunnelProfile = "CreateSplitTunnelProfile";
    public const string UpdateSplitTunnelProfile = "UpdateSplitTunnelProfile";
    public const string SaveSplitTunnelProfile = "SaveSplitTunnelProfile";
    public const string DeleteSplitTunnelProfile = "DeleteSplitTunnelProfile";
    public const string CloneSplitTunnelProfile = "CloneSplitTunnelProfile";
    public const string SetSplitTunnelMode = "SetSplitTunnelMode";
    public const string SetSplitTunnelProfile = "SetSplitTunnelProfile";
    public const string AddAppRule = "AddAppRule";
    public const string RemoveAppRule = "RemoveAppRule";
    public const string AddManualApp = "AddManualApp";
    public const string AddManualAppRule = "AddManualApp";
    public const string AddDomainRule = "AddDomainRule";
    public const string AddIpRule = "AddIpRule";
    public const string RemoveDomainRule = "RemoveDomainRule";
    public const string RemoveIpRule = "RemoveIpRule";
    public const string SetLanBypass = "SetLanBypass";
    public const string ReloadSplitTunnel = "ReloadSplitTunnel";
    public const string SetServiceRouting = "SetServiceRouting";
    public const string ListRunningApps = "ListRunningApps";
    public const string ListInstalledApps = "ListInstalledApps";
    public const string SetRenderOptions = "SetRenderOptions";
    public const string SetKillSwitch = "SetKillSwitch";
    public const string GetRuntimeHealth = "GetRuntimeHealth";
    public const string SetRuntimeHealth = "SetRuntimeHealth";
}

public static class IpcEvents
{
    public const string StatusChanged = "StatusChanged";
    public const string Traffic = "Traffic";
    public const string Log = "Log";
    public const string ServersUpdated = "ServersUpdated";

    /// <summary>
    /// One finished background auto-check batch. The payload is the serialized list of
    /// <c>CheckResult</c> values so the UI can update and re-sort the list without a full reload.
    /// </summary>
    public const string ServersChecked = "ServersChecked";

    /// <summary>
    /// Servers deleted by the background auto-checker after a failed check. The payload is the
    /// serialized list of removed server identifiers so the UI can drop the rows without a full reload.
    /// </summary>
    public const string ServersRemoved = "ServersRemoved";
    public const string SourceUpdated = "SourceUpdated";
    public const string RulesUpdated = "RulesUpdated";
    public const string Failover = "Failover";
    public const string Health = "Health";
    public const string Error = "Error";
}

public enum VpnConnectionMode
{
    Tunnel,
    SystemProxy,
}

public enum TunnelState
{
    Disconnected,
    Checking,
    Connecting,
    Connected,
    Reconnecting,
    Disconnecting,
    Failed,
}

public enum TunnelFailureKind
{
    None,
    AdminRequired,
    CoreMissing,
    WintunMissing,
    Conflict,
    ServerNotFound,
    ServerCheckFailed,
    InvalidConfig,
    CoreStartFailed,
    VerificationFailed,
    RouteOrDnsFailed,
    Unauthorized,
    InvalidRequest,
    Unsupported,
    Internal,
    Disconnected,
    Canceled,
}

public sealed record IpcRequest
{
    public required string Id { get; init; }

    public int ProtocolVersion { get; init; } = Ipc.ProtocolVersion;

    public required string Command { get; init; }

    public JsonElement Payload { get; init; }

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record IpcResponse
{
    public required string Id { get; init; }

    public bool Ok { get; init; }

    public JsonElement? Payload { get; init; }

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    public int ProtocolVersion { get; init; } = Ipc.ProtocolVersion;

    public static IpcResponse Success(string id, JsonElement payload) => new() { Id = id, Ok = true, Payload = payload };

    public static IpcResponse Failure(string id, string errorCode, string errorMessage) => new()
    {
        Id = id,
        Ok = false,
        ErrorCode = errorCode,
        ErrorMessage = errorMessage,
    };
}

public sealed record IpcEvent
{
    public required string Type { get; init; }

    public JsonElement Payload { get; init; }

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

public enum SplitTunnelUpdateOutcome
{
    NotConnected,
    RuleSetOnlyNoRestart,
    RestartRequired,
    RestartedConnectionsReset,
}

public sealed record SplitTunnelUpdateResult
{
    public SplitTunnelUpdateOutcome Outcome { get; init; }

    public bool ExistingConnectionsPreserved { get; init; }

    public string? Reason { get; init; }
}

public sealed record SplitTunnelEnabledRequest
{
    public required bool Enabled { get; init; }
}

public sealed record SplitTunnelProfileIdRequest
{
    public required string ProfileId { get; init; }
}

public sealed record SplitTunnelProfileNameRequest
{
    public required string Name { get; init; }

    public string? Mode { get; init; }
}

public sealed record SplitTunnelProfileCloneRequest
{
    public required string SourceId { get; init; }

    public required string NewName { get; init; }
}

public sealed record SplitTunnelModeRequest
{
    public required string Mode { get; init; }

    public string? ProfileId { get; init; }
}

public enum ServiceRoutingMode
{
    Default,
    ThroughVpn,
    Direct,
}

public sealed record ServiceRoutingRequest
{
    public ServiceRoutingMode? Ai { get; init; }

    public ServiceRoutingMode? YouTube { get; init; }

    public ServiceRoutingMode? Telegram { get; init; }
}

public sealed record ServiceRoutingState
{
    public ServiceRoutingMode Ai { get; init; } = ServiceRoutingMode.Default;

    public ServiceRoutingMode YouTube { get; init; } = ServiceRoutingMode.Default;

    public ServiceRoutingMode Telegram { get; init; } = ServiceRoutingMode.Default;

    public SplitTunnelUpdateResult? Update { get; init; }
}

public sealed record AddAppRuleRequest
{
    public string? ProfileId { get; init; }

    public required JsonElement App { get; init; }
}

public sealed record RemoveAppRuleRequest
{
    public string? ProfileId { get; init; }

    public required string Value { get; init; }

    public string MatchType { get; init; } = "ProcessName";
}

public sealed record AddManualAppRequest
{
    public string? ProfileId { get; init; }

    public required string ExePath { get; init; }

    public string? DisplayName { get; init; }
}

public sealed record AddDomainRuleRequest
{
    public string? ProfileId { get; init; }

    public required string Value { get; init; }

    public string Type { get; init; } = "Domain";
}

public sealed record AddIpRuleRequest
{
    public string? ProfileId { get; init; }

    public required string Cidr { get; init; }
}

public sealed record RemoveDomainRuleRequest
{
    public string? ProfileId { get; init; }

    public required string Value { get; init; }

    public string Type { get; init; } = "Domain";
}

public sealed record RemoveIpRuleRequest
{
    public string? ProfileId { get; init; }

    public required string Cidr { get; init; }
}

public sealed record SetLanBypassRequest
{
    public string? ProfileId { get; init; }

    public required bool LanBypass { get; init; }
}

public sealed record ApplicationSearchRequest
{
    public string? Search { get; init; }
}

public sealed record ConnectionStatus
{
    public TunnelState State { get; init; } = TunnelState.Disconnected;

    public VpnConnectionMode Mode { get; init; } = VpnConnectionMode.Tunnel;

    public string? ServerId { get; init; }

    public string? ServerName { get; init; }

    public string? Country { get; init; }

    public int? PingMs { get; init; }

    public double DownloadKbps { get; init; }

    public double UploadKbps { get; init; }

    public long SessionDownloadBytes { get; init; }

    public long SessionUploadBytes { get; init; }

    public DateTimeOffset? ConnectedAt { get; init; }

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    public string? ProfileName { get; init; }

    public bool KillSwitch { get; init; }
}

public sealed record RenderOptionsRequest
{
    public bool? BlockIpv6 { get; init; }

    public bool? IncludeIpv6Address { get; init; }

    public bool? LanBypass { get; init; }

    public bool? DnsLeakProtection { get; init; }

    public bool? StrictRoute { get; init; }
}

public sealed record RenderOptionsState
{
    public bool BlockIpv6 { get; init; }

    public bool IncludeIpv6Address { get; init; }

    public bool LanBypass { get; init; }

    public bool DnsLeakProtection { get; init; }

    public bool StrictRoute { get; init; }
}

public sealed record ConnectRequest
{
    public required string ServerId { get; init; }

    public VpnConnectionMode Mode { get; init; } = VpnConnectionMode.Tunnel;
}

public sealed record ConnectBestRequest
{
    public string? Protocol { get; init; }

    public string? Country { get; init; }

    public bool FavoritesOnly { get; init; }

    public string? SourceId { get; init; }

    public bool CheckServers { get; init; } = true;

    public VpnConnectionMode Mode { get; init; } = VpnConnectionMode.Tunnel;
}

public sealed record ServerSummary
{
    public required string Id { get; init; }

    public required string Protocol { get; init; }

    public required string Host { get; init; }

    public required int Port { get; init; }

    public required string DisplayName { get; init; }

    public string? Country { get; init; }

    public string? Source { get; init; }

    public bool IsFavorite { get; init; }

    public bool IsEnabled { get; init; }

    public int? LatencyMs { get; init; }

    public double? DownloadKbps { get; init; }

    public double? UploadKbps { get; init; }

    public double? JitterMs { get; init; }

    public DateTimeOffset? LastCheckedAt { get; init; }

    public DateTimeOffset? LastSuccessAt { get; init; }

    public string? LastError { get; init; }
}

public sealed record SourceSummary
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Url { get; init; }

    public bool Enabled { get; init; }

    public bool AutoUpdate { get; init; }

    public DateTimeOffset? LastFetchAt { get; init; }

    public DateTimeOffset? LastSuccessAt { get; init; }

    public string? LastError { get; init; }
}

public sealed record SetFavoriteRequest
{
    public required string ServerId { get; init; }

    public required bool IsFavorite { get; init; }
}

public sealed record AddSourceRequest
{
    public required string Url { get; init; }

    public string? Name { get; init; }

    public int UpdateIntervalMinutes { get; init; } = 60;

    public string? SourceType { get; init; }
}

public sealed record ManualServerRequest
{
    public required string ServerOrWireGuardConfig { get; init; }
}

public sealed record SourceIdRequest
{
    public required string SourceId { get; init; }

    public bool RemoveServers { get; init; }
}

public sealed record KillSwitchRequest
{
    public required bool Enabled { get; init; }
}

public sealed record RuntimeHealthRequest
{
    public required bool Enabled { get; init; }
}

public sealed record RuntimeHealthState
{
    public bool Enabled { get; init; }

    public int ProbeIntervalSeconds { get; init; }

    public int ProbeTimeoutSeconds { get; init; }

    public int FailureThreshold { get; init; }

    public int ConsecutiveFailures { get; init; }

    public bool? LastProbeHealthy { get; init; }

    public DateTimeOffset? LastProbeAt { get; init; }

    public int FailoverCandidates { get; init; }
}
