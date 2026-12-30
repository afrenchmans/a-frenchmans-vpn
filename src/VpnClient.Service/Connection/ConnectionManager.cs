using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Microsoft.Extensions.Logging;
using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.Core.Persistence;
using VpnClient.Core.Security;
using VpnClient.Core.SingBox;
using VpnClient.Core.Sources;
using VpnClient.Core.SplitTunneling;
using VpnClient.Service.Apps;
using VpnClient.Service.Checking;
using VpnClient.Service.CoreProcess;
using VpnClient.Service.System;

using IpcContracts = VpnClient.Contracts.Ipc;

namespace VpnClient.Service.Connection;

[SupportedOSPlatform("windows")]
public sealed partial class ConnectionManager : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private const int FallbackProbeChunkSize = 4;
    private const int FallbackProbePoolSize = 16;
    private const int MaxFallbackConnectAttempts = 4;
    private const int CheckAllBatchSize = 4;
    private const int CheckAllPersistBatchSize = 32;
    private const int MaxConnectBestAttempts = 4;
    private static readonly TimeSpan ConnectBestTotalBudget = TimeSpan.FromSeconds(150);
    private static readonly TimeSpan FallbackProbeBudget = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FallbackTotalBudget = TimeSpan.FromSeconds(95);
    private static readonly HttpClient TrafficHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };
    private static readonly string[] Capabilities =
    [
        "Tunnel", "SystemProxy", "VLESS", "VMess", "Trojan", "Shadowsocks", "WireGuard",
        "ConnectBest", "Checks", "Sources", "Favorites", "Recovery", "IPv6Block", "DnsLeakProtection",
        "SplitTunneling", "PerApp", "ProcessName", "ProcessPath", "ProcessPathRegex", "Domains", "IpCidrs", "LanBypass",
        "Profiles", "BanksDirect", "UwpConditional", "Helpers", "ServiceRouting", "RuleSetReload", "RestartFallback", "ApplicationDiscovery",
        "KillSwitch", "AutomaticFailover", "RuntimeHealth",
    ];
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private readonly object _activeOperationsSync = new();
    private readonly object _trafficSync = new();
    private readonly HashSet<CancellationTokenSource> _activeOperations = [];

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
    private readonly IServerRepository _serverRepository;
    private readonly IServerCheckRepository _checkRepository;
    private readonly ISplitTunnelRepository _splitTunnelRepository;
    private readonly ServiceRoutingCommandHandler _serviceRoutingCommandHandler;
    private readonly IServerChecker _serverChecker;
    private readonly IServerChecker _bulkServerChecker;
    private readonly ServerCheckGate _serverCheckGate;
    private readonly ConnectBestSelector _connectBest;
    private readonly SourceSyncService _sourceSync;
    private readonly IApplicationDiscoveryService _applicationDiscovery;
    private readonly SingBoxProcess _core;
    private readonly RecoveryManager _recovery;
    private readonly IProxyHttpChecker _verificationProxy;
    private readonly IKillSwitchManager _killSwitch;
    private SingBoxRenderOptions _renderOptions;
    private readonly IReadOnlyList<Uri> _verificationUrls;
    private readonly TimeSpan _verificationTimeout;
    private readonly RuntimeHealthOptions _runtimeHealthOptions;
    private readonly RuntimeHealthTracker _healthTracker = new();
    private readonly ConcurrentQueue<string> _recentConnectionLogs = new();
    private readonly ILogger<ConnectionManager>? _logger;

    private ConnectionStatus _status = new();
    private VpnConnectionMode _defaultMode = VpnConnectionMode.Tunnel;
    private bool _killSwitchEnabled;
    private bool _runtimeHealthEnabled;
    private bool _disconnectPendingCleanup;
    private ServerConfig? _currentServer;
    private SplitTunnelingOptions _currentSplitTunneling = new();
    private string? _connectionId;
    private ProxyApplication? _proxyApplication;
    private DateTimeOffset? _connectedAt;
    private long _sessionDownloadBytes;
    private long _sessionUploadBytes;
    private double _downloadKbps;
    private double _uploadKbps;
    private CancellationTokenSource? _trafficCts;
    private Task? _trafficTask;
    private long _operationEpoch;
    private Uri? _runtimeProbeProxy;
    private IReadOnlyList<ServerConfig> _runtimeFailoverCandidates = [];
    private bool? _lastHealthProbeHealthy;
    private DateTimeOffset? _lastHealthCheckAt;

    public ConnectionManager(
        IServerRepository serverRepository,
        IServerCheckRepository checkRepository,
        ISplitTunnelRepository splitTunnelRepository,
        IServerChecker serverChecker,
        ConnectBestSelector connectBest,
        SourceSyncService sourceSync,
        IApplicationDiscoveryService applicationDiscovery,
        SingBoxProcess core,
        RecoveryManager recovery,
        IProxyHttpChecker verificationProxy,
        SingBoxRenderOptions? renderOptions = null,
        IReadOnlyList<Uri>? verificationUrls = null,
        TimeSpan? verificationTimeout = null,
        IKillSwitchManager? killSwitch = null,
        RuntimeHealthOptions? runtimeHealthOptions = null,
        ServerCheckGate? serverCheckGate = null,
        IServerChecker? bulkServerChecker = null,
        ILogger<ConnectionManager>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(serverRepository);
        ArgumentNullException.ThrowIfNull(checkRepository);
        ArgumentNullException.ThrowIfNull(splitTunnelRepository);
        ArgumentNullException.ThrowIfNull(serverChecker);
        ArgumentNullException.ThrowIfNull(connectBest);
        ArgumentNullException.ThrowIfNull(sourceSync);
        ArgumentNullException.ThrowIfNull(applicationDiscovery);
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(recovery);
        ArgumentNullException.ThrowIfNull(verificationProxy);
        _serverRepository = serverRepository;
        _checkRepository = checkRepository;
        _splitTunnelRepository = splitTunnelRepository;
        _serviceRoutingCommandHandler = new ServiceRoutingCommandHandler(splitTunnelRepository);
        _serverChecker = serverChecker;
        _bulkServerChecker = bulkServerChecker ?? serverChecker;
        _connectBest = connectBest;
        _sourceSync = sourceSync;
        _applicationDiscovery = applicationDiscovery;
        _core = core;
        _recovery = recovery;
        _verificationProxy = verificationProxy;
        _killSwitch = killSwitch ?? new WfpKillSwitch();
        _killSwitchEnabled = KillSwitchStateStore.ReadEnabled();
        _status = _status with { KillSwitch = _killSwitchEnabled };
        _renderOptions = renderOptions ?? new SingBoxRenderOptions();
        if (verificationUrls is not null && verificationUrls.Count == 0)
        {
            throw new ArgumentException("At least one verification URL is required.", nameof(verificationUrls));
        }

        _verificationUrls = verificationUrls?.ToArray() ?? VerificationDefaults.Urls;
        _verificationTimeout = verificationTimeout ?? TimeSpan.FromSeconds(15);
        _runtimeHealthOptions = runtimeHealthOptions ?? new RuntimeHealthOptions();
        _runtimeHealthOptions.Validate();
        _runtimeHealthEnabled = _runtimeHealthOptions.Enabled;
        _serverCheckGate = serverCheckGate ?? new ServerCheckGate();
        _logger = logger;
    }

    private CancellationTokenSource RegisterCancelableOperation(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_activeOperationsSync)
        {
            _activeOperations.Add(source);
        }

        return source;
    }

    private void UnregisterCancelableOperation(CancellationTokenSource source)
    {
        lock (_activeOperationsSync)
        {
            _activeOperations.Remove(source);
        }
    }

    private void CancelActiveOperations()
    {
        CancellationTokenSource[] sources;
        lock (_activeOperationsSync)
        {
            sources = [.. _activeOperations];
        }

        foreach (var source in sources)
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public event Action<IpcEvent>? EventRaised;

    public ConnectionStatus Status => BuildStatusSnapshot();

    public TimeSpan RuntimeHealthProbeInterval => _runtimeHealthOptions.ProbeInterval;

    public async Task<IpcResponse> ExecuteAsync(IpcRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var payload = await ExecuteCommandAsync(request, cancellationToken).ConfigureAwait(false);
            return IpcResponse.Success(request.Id, payload);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return IpcResponse.Failure(request.Id, nameof(TunnelFailureKind.Canceled), "Operation was canceled.");
        }
        catch (OperationCanceledException)
        {
            return IpcResponse.Failure(request.Id, nameof(TunnelFailureKind.Canceled), "Operation was canceled.");
        }
        catch (VpnConnectionException ex)
        {
            return IpcResponse.Failure(request.Id, ex.Code, SensitiveDataSanitizer.Sanitize(ex.Message));
        }
        catch (FormatException ex)
        {
            return IpcResponse.Failure(request.Id, nameof(TunnelFailureKind.InvalidRequest), SensitiveDataSanitizer.Sanitize(ex.Message));
        }
        catch (JsonException ex)
        {
            return IpcResponse.Failure(request.Id, nameof(TunnelFailureKind.InvalidRequest), "Invalid command payload. " + ex.GetType().Name);
        }
        catch (NotSupportedException ex)
        {
            return IpcResponse.Failure(request.Id, nameof(TunnelFailureKind.Unsupported), SensitiveDataSanitizer.Sanitize(ex.Message));
        }
        catch (Exception ex)
        {
            // Never return raw exception messages: HTTP/config/core errors can contain URLs or share-link secrets.
            PublishError(ex.GetType().Name, ex.Message);
            return IpcResponse.Failure(request.Id, nameof(TunnelFailureKind.Internal), "Operation failed. Check sanitized service logs. Error type: " + ex.GetType().Name);
        }
    }

    private async Task<JsonElement> ExecuteCommandAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        switch (request.Command)
        {
            case IpcCommands.Hello:
                return ToJson(new
                {
                    ProtocolVersion = IpcContracts.ProtocolVersion,
                    Capabilities,
                });

            case IpcCommands.Ping:
                return ToJson(new { Pong = true, UtcNow = DateTimeOffset.UtcNow });

            case IpcCommands.GetStatus:
                return ToJson(BuildStatusSnapshot());

            case IpcCommands.Connect:
            case IpcCommands.ConnectServer:
                {
                    var connect = ReadPayload<ConnectRequest>(request.Payload);
                    await ConnectAsync(connect.ServerId, connect.Mode, cancellationToken).ConfigureAwait(false);
                    return ToJson(_status);
                }

            case IpcCommands.ConnectBest:
                {
                    var best = ReadPayload<ConnectBestRequest>(request.Payload);
                    ServerProtocol? protocol = null;
                    if (!string.IsNullOrWhiteSpace(best.Protocol))
                    {
                        if (!Enum.TryParse<ServerProtocol>(best.Protocol, ignoreCase: true, out var parsed))
                        {
                            throw new FormatException("Unknown protocol filter.");
                        }

                        protocol = parsed;
                    }

                    var filter = new ConnectBestFilter
                    {
                        Protocol = protocol,
                        Country = string.IsNullOrWhiteSpace(best.Country) ? null : best.Country.Trim(),
                        FavoritesOnly = best.FavoritesOnly,
                        SourceId = string.IsNullOrWhiteSpace(best.SourceId) ? null : best.SourceId,
                        OnlyEnabled = true,
                    };
                    await ConnectBestAsync(filter, best.Mode, best.CheckServers, cancellationToken).ConfigureAwait(false);
                    return ToJson(_status);
                }

            case IpcCommands.Disconnect:
                await DisconnectAsync(cancellationToken).ConfigureAwait(false);
                return ToJson(BuildStatusSnapshot());

            case IpcCommands.Reconnect:
                {
                    var serverId = _status.ServerId ?? _currentServer?.Id;
                    if (string.IsNullOrWhiteSpace(serverId))
                    {
                        throw new VpnConnectionException(nameof(TunnelFailureKind.ServerNotFound), "No previous server to reconnect.");
                    }

                    var mode = _status.Mode;
                    await ConnectAsync(serverId, mode, cancellationToken).ConfigureAwait(false);
                    return ToJson(_status);
                }

            case IpcCommands.ListServers:
                await _serverRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
                await _checkRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
                var latestChecks = (await _checkRepository.GetLatestResultsAsync(cancellationToken).ConfigureAwait(false))
                    .ToDictionary(static check => check.ServerId, StringComparer.OrdinalIgnoreCase);
                var servers = await _serverRepository.ListServersAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                return ToJson(servers.Select(server => ToServerSummary(server, latestChecks.GetValueOrDefault(server.Id))).ToList());

            case IpcCommands.GetServer:
                {
                    var id = ReadPayload<string>(request.Payload);
                    var server = await _serverRepository.GetServerAsync(id, cancellationToken).ConfigureAwait(false);
                    return server is null ? ToJson((object?)null) : ToJson(ToServerSummary(server, latestCheck: null));
                }

            case IpcCommands.CheckServer:
                {
                    var id = ReadPayload<string>(request.Payload);
                    var server = await _serverRepository.GetServerAsync(id, cancellationToken).ConfigureAwait(false)
                        ?? throw new VpnConnectionException(nameof(TunnelFailureKind.ServerNotFound), "Server not found.");
                    var result = await _serverCheckGate.RunForegroundAsync(
                        token => _serverChecker.CheckAsync(server, token),
                        cancellationToken).ConfigureAwait(false);
                    await _checkRepository.AddResultAsync(result, cancellationToken).ConfigureAwait(false);
                    Publish(IpcEvents.ServersUpdated, _status);
                    return ToJson(result);
                }

            case IpcCommands.CheckAllServers:
                {
                    await _serverRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
                    await _checkRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
                    var allServers = await _serverRepository.ListServersAsync(new ServerFilter { Enabled = true }, cancellationToken).ConfigureAwait(false);
                    // Bulk checks answer "which servers are reachable" and skip the expensive speed
                    // measurement; speed is reserved for Connect Best and single-server checks.
                    // The gate is taken per small batch instead of once for the entire catalogue so
                    // a multi-hour "check all" never parks manual checks, Connect Best or failover
                    // probes behind one holder; the priority queue lets waiting foreground work go
                    // next. Results are persisted incrementally, so Cancel keeps finished batches.
                    var allResults = new List<CheckResult>(allServers.Count);
                    var pendingResults = new List<CheckResult>(CheckAllPersistBatchSize);
                    try
                    {
                        foreach (var batch in allServers.Chunk(CheckAllBatchSize))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var batchResults = await _serverCheckGate.RunForegroundAsync(
                                token => _bulkServerChecker.CheckManyAsync(batch, token),
                                cancellationToken).ConfigureAwait(false);
                            allResults.AddRange(batchResults);
                            pendingResults.AddRange(batchResults);
                            if (pendingResults.Count >= CheckAllPersistBatchSize)
                            {
                                await _checkRepository.AddResultsAsync(pendingResults, cancellationToken).ConfigureAwait(false);
                                pendingResults.Clear();
                            }
                        }
                    }
                    finally
                    {
                        if (pendingResults.Count > 0)
                        {
                            try
                            {
                                await _checkRepository.AddResultsAsync(pendingResults, CancellationToken.None).ConfigureAwait(false);
                            }
                            catch (Exception)
                            {
                                // Cancellation or shutdown must not be masked by a diagnostics write failure.
                            }
                        }

                        if (allResults.Count > 0)
                        {
                            Publish(IpcEvents.ServersUpdated, _status);
                        }
                    }

                    return ToJson(allResults);
                }

            case IpcCommands.AddManualServer:
                {
                    var manual = ReadPayload<ManualServerRequest>(request.Payload);
                    var added = await _sourceSync.AddManualServerAsync(manual.ServerOrWireGuardConfig, cancellationToken).ConfigureAwait(false);
                    Publish(IpcEvents.ServersUpdated, _status);
                    return ToJson(added.Select(server => ToServerSummary(server, latestCheck: null)).ToList());
                }

            case IpcCommands.RemoveServer:
                {
                    var id = ReadPayload<string>(request.Payload);
                    if (_status.ServerId == id)
                    {
                        await DisconnectAsync(cancellationToken).ConfigureAwait(false);
                    }

                    var removed = await _serverRepository.RemoveServerAsync(id, cancellationToken).ConfigureAwait(false);
                    Publish(IpcEvents.ServersUpdated, _status);
                    return ToJson(new { Removed = removed });
                }

            case IpcCommands.SetFavorite:
                {
                    var favorite = ReadPayload<SetFavoriteRequest>(request.Payload);
                    var updated = await _serverRepository.SetFavoriteAsync(favorite.ServerId, favorite.IsFavorite, cancellationToken).ConfigureAwait(false);
                    Publish(IpcEvents.ServersUpdated, _status);
                    return ToJson(new { Updated = updated });
                }

            case IpcCommands.ListSources:
                await _serverRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
                var listSources = await _serverRepository.ListSourcesAsync(cancellationToken).ConfigureAwait(false);
                return ToJson(listSources.Select(static source => new SourceSummary
                {
                    Id = source.Id,
                    Name = source.Name,
                    Url = source.Url,
                    Enabled = source.Enabled,
                    AutoUpdate = source.AutoUpdate,
                    LastFetchAt = source.LastFetchAt,
                    LastSuccessAt = source.LastSuccessAt,
                    LastError = source.LastError,
                }).ToList());

            case IpcCommands.AddSource:
                {
                    var add = ReadPayload<AddSourceRequest>(request.Payload);
                    VpnClient.Core.Models.ServerSourceType sourceType = VpnClient.Core.Models.ServerSourceType.Auto;
                    if (!string.IsNullOrWhiteSpace(add.SourceType)
                        && !Enum.TryParse(add.SourceType, ignoreCase: true, out sourceType))
                    {
                        throw new FormatException("Unknown source type.");
                    }

                    var source = await _sourceSync.AddSourceAsync(
                        add.Url,
                        add.Name,
                        sourceType,
                        updateIntervalMinutes: Math.Max(1, add.UpdateIntervalMinutes),
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    var result = await _sourceSync.RefreshSourceAsync(source, cancellationToken).ConfigureAwait(false);
                    NotifySourcesUpdated();
                    return ToJson(new { SourceId = source.Id, result.ServerCount, result.ParseErrorCount, result.Error });
                }

            case IpcCommands.RemoveSource:
                {
                    var remove = ReadPayload<SourceIdRequest>(request.Payload);
                    var removed = await _serverRepository.RemoveSourceAsync(remove.SourceId, remove.RemoveServers, cancellationToken).ConfigureAwait(false);
                    NotifySourcesUpdated();
                    return ToJson(new { Removed = removed });
                }

            case IpcCommands.RefreshSource:
                {
                    var id = ReadPayload<string>(request.Payload);
                    var source = await _serverRepository.GetSourceAsync(id, cancellationToken).ConfigureAwait(false)
                        ?? throw new VpnConnectionException(nameof(TunnelFailureKind.ServerNotFound), "Source not found.");
                    var result = await _sourceSync.RefreshSourceAsync(source, cancellationToken).ConfigureAwait(false);
                    NotifySourcesUpdated();
                    return ToJson(result);
                }

            case IpcCommands.RefreshAllSources:
                var refreshSources = await _serverRepository.ListSourcesAsync(cancellationToken).ConfigureAwait(false);
                var refreshed = 0;
                var results = new List<SourceSyncResult>();
                foreach (var source in refreshSources.Where(static source => source.Enabled && source.Id != "manual" && source.Url.StartsWith("manual://", StringComparison.OrdinalIgnoreCase) == false))
                {
                    var sourceResult = await _sourceSync.RefreshSourceAsync(source, cancellationToken).ConfigureAwait(false);
                    results.Add(sourceResult);
                    if (sourceResult.IsSuccess)
                    {
                        refreshed++;
                    }
                }

                NotifySourcesUpdated();
                return ToJson(new { Refreshed = refreshed, Results = results });

            case IpcCommands.GetSplitTunneling:
                await _splitTunnelRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
                var splitEnabled = await _splitTunnelRepository.GetSplitTunnelingEnabledAsync(cancellationToken).ConfigureAwait(false);
                var activeProfile = await _splitTunnelRepository.GetActiveProfileAsync(cancellationToken).ConfigureAwait(false);
                var profiles = await _splitTunnelRepository.ListProfilesAsync(cancellationToken).ConfigureAwait(false);
                return ToJson(new { Enabled = splitEnabled, Profile = activeProfile, Profiles = profiles });

            case IpcCommands.SetSplitTunnelingEnabled:
                var enabledRequest = ReadPayload<SplitTunnelEnabledRequest>(request.Payload);
                await _splitTunnelRepository.SetSplitTunnelingEnabledAsync(enabledRequest.Enabled, cancellationToken).ConfigureAwait(false);
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.ListSplitTunnelProfiles:
                await _splitTunnelRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
                return ToJson(await _splitTunnelRepository.ListProfilesAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.GetSplitTunnelProfile:
                var profileIdRequest = ReadPayload<SplitTunnelProfileIdRequest>(request.Payload);
                return ToJson(await _splitTunnelRepository.GetProfileAsync(profileIdRequest.ProfileId, cancellationToken).ConfigureAwait(false));

            case IpcCommands.CreateSplitTunnelProfile:
                var createProfile = ReadPayload<SplitTunnelProfileNameRequest>(request.Payload);
                SplitTunnelMode createMode = SplitTunnelMode.AllThroughVpnExceptSelected;
                if (!string.IsNullOrWhiteSpace(createProfile.Mode) && !Enum.TryParse(createProfile.Mode, ignoreCase: true, out createMode))
                {
                    throw new FormatException("Unknown split-tunneling mode.");
                }

                var createdProfile = await _splitTunnelRepository.SaveProfileAsync(new SplitTunnelProfile
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = createProfile.Name.Trim(),
                    Mode = createMode,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                }, cancellationToken).ConfigureAwait(false);
                return ToJson(createdProfile);

            case IpcCommands.UpdateSplitTunnelProfile:
            case IpcCommands.SaveSplitTunnelProfile:
                var updatedProfile = ReadPayload<SplitTunnelProfile>(request.Payload);
                SplitTunnelingRenderer.Validate(updatedProfile);
                var savedProfile = await _splitTunnelRepository.SaveProfileAsync(updatedProfile, cancellationToken).ConfigureAwait(false);
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false) with { Reason = savedProfile.Name });

            case IpcCommands.DeleteSplitTunnelProfile:
                var deleteProfileId = ReadPayload<SplitTunnelProfileIdRequest>(request.Payload);
                var removedProfile = await _splitTunnelRepository.DeleteProfileAsync(deleteProfileId.ProfileId, cancellationToken).ConfigureAwait(false);
                var reloadAfterDelete = await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false);
                return ToJson(reloadAfterDelete with { Reason = removedProfile ? "Profile removed." : "Profile not found." });

            case IpcCommands.CloneSplitTunnelProfile:
                var clone = ReadPayload<SplitTunnelProfileCloneRequest>(request.Payload);
                var cloned = await _splitTunnelRepository.CloneProfileAsync(clone.SourceId, clone.NewName, cancellationToken).ConfigureAwait(false);
                return ToJson(cloned);

            case IpcCommands.SetSplitTunnelMode:
                var modeRequest = ReadPayload<SplitTunnelModeRequest>(request.Payload);
                if (!Enum.TryParse<SplitTunnelMode>(modeRequest.Mode, ignoreCase: true, out var splitMode))
                {
                    throw new FormatException("Unknown split-tunneling mode.");
                }

                var modeProfile = await GetSplitTunnelProfileAsync(modeRequest.ProfileId, cancellationToken).ConfigureAwait(false);
                await _splitTunnelRepository.SaveProfileAsync(modeProfile with { Mode = splitMode }, cancellationToken).ConfigureAwait(false);
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.SetSplitTunnelProfile:
                var activeProfileRequest = ReadPayload<SplitTunnelProfileIdRequest>(request.Payload);
                await _splitTunnelRepository.SetActiveProfileAsync(activeProfileRequest.ProfileId, cancellationToken).ConfigureAwait(false);
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.AddAppRule:
                var addApp = ReadPayload<AddAppRuleRequest>(request.Payload);
                var addAppProfile = await GetSplitTunnelProfileAsync(addApp.ProfileId, cancellationToken).ConfigureAwait(false);
                var appRule = addApp.App.Deserialize<AppRule>(JsonOptions) ?? throw new FormatException("App rule is required.");
                if (string.IsNullOrWhiteSpace(appRule.Value))
                {
                    throw new FormatException("App rule value is required.");
                }

                if (addAppProfile.Apps.Any(existing => existing.MatchType == appRule.MatchType && string.Equals(existing.Value, appRule.Value, appRule.MatchType == AppMatchType.ProcessName ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                {
                    return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));
                }

                var apps = addAppProfile.Apps.ToList();
                apps.Add(appRule);
                await _splitTunnelRepository.SaveProfileAsync(addAppProfile with { Apps = apps }, cancellationToken).ConfigureAwait(false);
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.AddManualApp:
                var manualApp = ReadPayload<AddManualAppRequest>(request.Payload);
                var manualProfile = await GetSplitTunnelProfileAsync(manualApp.ProfileId, cancellationToken).ConfigureAwait(false);
                var manualRule = AppRule.FromExecutable(manualApp.ExePath, manualApp.DisplayName);
                var manualApps = manualProfile.Apps.ToList();
                if (!manualApps.Any(existing => existing.MatchType == AppMatchType.ProcessPath && string.Equals(existing.Value, manualRule.Value, StringComparison.OrdinalIgnoreCase)))
                {
                    manualApps.Add(manualRule);
                    await _splitTunnelRepository.SaveProfileAsync(manualProfile with { Apps = manualApps }, cancellationToken).ConfigureAwait(false);
                }

                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.RemoveAppRule:
                var removeApp = ReadPayload<RemoveAppRuleRequest>(request.Payload);
                var removeAppProfile = await GetSplitTunnelProfileAsync(removeApp.ProfileId, cancellationToken).ConfigureAwait(false);
                if (!Enum.TryParse<AppMatchType>(removeApp.MatchType, ignoreCase: true, out var appMatchType))
                {
                    throw new FormatException("Unknown app match type.");
                }

                var remainingApps = removeAppProfile.Apps
                    .Where(existing => !(existing.MatchType == appMatchType && string.Equals(existing.Value, removeApp.Value, appMatchType == AppMatchType.ProcessName ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                    .ToList();
                await _splitTunnelRepository.SaveProfileAsync(removeAppProfile with { Apps = remainingApps }, cancellationToken).ConfigureAwait(false);
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.AddDomainRule:
                var addDomain = ReadPayload<AddDomainRuleRequest>(request.Payload);
                var addDomainProfile = await GetSplitTunnelProfileAsync(addDomain.ProfileId, cancellationToken).ConfigureAwait(false);
                if (!Enum.TryParse<DomainMatchType>(addDomain.Type, ignoreCase: true, out var domainMatchType))
                {
                    throw new FormatException("Unknown domain match type.");
                }

                var domainValue = addDomain.Value.Trim();
                if (domainValue.Length == 0)
                {
                    throw new FormatException("Domain rule value is required.");
                }

                if (!addDomainProfile.Domains.Any(existing => existing.Type == domainMatchType && string.Equals(existing.Value, domainValue, StringComparison.OrdinalIgnoreCase)))
                {
                    var domains = addDomainProfile.Domains.ToList();
                    domains.Add(new DomainRule { Type = domainMatchType, Value = domainValue });
                    await _splitTunnelRepository.SaveProfileAsync(addDomainProfile with { Domains = domains }, cancellationToken).ConfigureAwait(false);
                }

                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.RemoveDomainRule:
                var removeDomain = ReadPayload<RemoveDomainRuleRequest>(request.Payload);
                var removeDomainProfile = await GetSplitTunnelProfileAsync(removeDomain.ProfileId, cancellationToken).ConfigureAwait(false);
                if (!Enum.TryParse<DomainMatchType>(removeDomain.Type, ignoreCase: true, out var removeDomainType))
                {
                    throw new FormatException("Unknown domain match type.");
                }

                var remainingDomains = removeDomainProfile.Domains
                    .Where(existing => !(existing.Type == removeDomainType && string.Equals(existing.Value, removeDomain.Value.Trim(), StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                await _splitTunnelRepository.SaveProfileAsync(removeDomainProfile with { Domains = remainingDomains }, cancellationToken).ConfigureAwait(false);
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.AddIpRule:
                var addIp = ReadPayload<AddIpRuleRequest>(request.Payload);
                var addIpProfile = await GetSplitTunnelProfileAsync(addIp.ProfileId, cancellationToken).ConfigureAwait(false);
                var cidr = addIp.Cidr.Trim();
                if (cidr.Length == 0)
                {
                    throw new FormatException("IP/CIDR rule value is required.");
                }

                // Full renderer validation runs in SplitTunnelingRenderer.Validate on save.
                if (!addIpProfile.IpCidrs.Any(existing => string.Equals(existing.Trim(), cidr, StringComparison.OrdinalIgnoreCase)))
                {
                    var ipCidrs = addIpProfile.IpCidrs.ToList();
                    ipCidrs.Add(cidr);
                    await _splitTunnelRepository.SaveProfileAsync(addIpProfile with { IpCidrs = ipCidrs }, cancellationToken).ConfigureAwait(false);
                }

                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.RemoveIpRule:
                var removeIp = ReadPayload<RemoveIpRuleRequest>(request.Payload);
                var removeIpProfile = await GetSplitTunnelProfileAsync(removeIp.ProfileId, cancellationToken).ConfigureAwait(false);
                var remainingIps = removeIpProfile.IpCidrs.Where(existing => !string.Equals(existing.Trim(), removeIp.Cidr.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                await _splitTunnelRepository.SaveProfileAsync(removeIpProfile with { IpCidrs = remainingIps }, cancellationToken).ConfigureAwait(false);
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.SetLanBypass:
                var lan = ReadPayload<SetLanBypassRequest>(request.Payload);
                var lanProfile = await GetSplitTunnelProfileAsync(lan.ProfileId, cancellationToken).ConfigureAwait(false);
                await _splitTunnelRepository.SaveProfileAsync(lanProfile with { LanBypass = lan.LanBypass }, cancellationToken).ConfigureAwait(false);
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.ReloadSplitTunnel:
                return ToJson(await ReloadSplitTunnelAsync(cancellationToken).ConfigureAwait(false));

            case IpcCommands.SetServiceRouting:
                return ToJson(await _serviceRoutingCommandHandler.ApplyAsync(
                    ReadPayload<ServiceRoutingRequest>(request.Payload),
                    ReloadSplitTunnelAsync,
                    cancellationToken).ConfigureAwait(false));

            case IpcCommands.ListRunningApps:
                var runningSearch = ReadOptionalSearch(request.Payload);
                return ToJson(await _applicationDiscovery.ListRunningApplicationsAsync(runningSearch, cancellationToken).ConfigureAwait(false));

            case IpcCommands.ListInstalledApps:
                var installedSearch = ReadOptionalSearch(request.Payload);
                return ToJson(await _applicationDiscovery.ListInstalledApplicationsAsync(installedSearch, cancellationToken).ConfigureAwait(false));

            case IpcCommands.GetLogs:
                var logs = _recentConnectionLogs.TakeLast(150)
                    .Concat(_core.GetRecentLogs(limit: 350))
                    .TakeLast(500)
                    .ToList();
                return ToJson(logs);

            case IpcCommands.SetConnectionMode:
                _defaultMode = ReadPayload<VpnConnectionMode>(request.Payload);
                return ToJson(new { Mode = _defaultMode });

            case IpcCommands.SetKillSwitch:
                var killSwitchRequest = ReadPayload<KillSwitchRequest>(request.Payload);
                await SetKillSwitchAsync(killSwitchRequest.Enabled, cancellationToken).ConfigureAwait(false);
                return ToJson(_status);

            case IpcCommands.GetRuntimeHealth:
                return ToJson(GetRuntimeHealthState());

            case IpcCommands.SetRuntimeHealth:
                var runtimeHealthRequest = ReadPayload<RuntimeHealthRequest>(request.Payload);
                await SetRuntimeHealthAsync(runtimeHealthRequest.Enabled, cancellationToken).ConfigureAwait(false);
                return ToJson(GetRuntimeHealthState());

            case IpcCommands.SetRenderOptions:
                var renderOptionsRequest = ReadPayload<RenderOptionsRequest>(request.Payload);
                _renderOptions = _renderOptions with
                {
                    BlockIpv6 = renderOptionsRequest.BlockIpv6 ?? _renderOptions.BlockIpv6,
                    IncludeIpv6Address = renderOptionsRequest.IncludeIpv6Address ?? _renderOptions.IncludeIpv6Address,
                    LanBypass = renderOptionsRequest.LanBypass ?? _renderOptions.LanBypass,
                    DnsLeakProtection = renderOptionsRequest.DnsLeakProtection ?? _renderOptions.DnsLeakProtection,
                    StrictRoute = renderOptionsRequest.StrictRoute ?? _renderOptions.StrictRoute,
                };
                return ToJson(new RenderOptionsState
                {
                    BlockIpv6 = _renderOptions.BlockIpv6,
                    IncludeIpv6Address = _renderOptions.IncludeIpv6Address,
                    LanBypass = _renderOptions.LanBypass,
                    DnsLeakProtection = _renderOptions.DnsLeakProtection,
                    StrictRoute = _renderOptions.StrictRoute,
                });

            default:
                throw new VpnConnectionException(nameof(TunnelFailureKind.InvalidRequest), "Unknown command.");
        }
    }

    public async Task ConnectAsync(string serverId, VpnConnectionMode mode = VpnConnectionMode.Tunnel, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        var epoch = Volatile.Read(ref _operationEpoch);
        using var operationCts = RegisterCancelableOperation(cancellationToken);
        var operationToken = operationCts.Token;
        var lockTaken = false;
        try
        {
            await _operationLock.WaitAsync(operationToken).ConfigureAwait(false);
            lockTaken = true;
            if (epoch != Volatile.Read(ref _operationEpoch))
            {
                throw new OperationCanceledException(operationToken);
            }

            await _serverRepository.InitializeAsync(operationToken).ConfigureAwait(false);
            await _checkRepository.InitializeAsync(operationToken).ConfigureAwait(false);
            var server = await _serverRepository.GetServerAsync(serverId, operationToken).ConfigureAwait(false)
                ?? throw new VpnConnectionException(nameof(TunnelFailureKind.ServerNotFound), "Server not found.");
            if (!server.IsEnabled)
            {
                throw new VpnConnectionException(nameof(TunnelFailureKind.ServerNotFound), "Server is disabled.");
            }

            // Manual selection is authoritative while the selected server works: runtime supervision may
            // reconnect it, and only a real connection failure may trigger a verified fallback server.
            _runtimeFailoverCandidates = [];
            try
            {
                await DisconnectCoreAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _disconnectPendingCleanup = true;
                SetState(
                    TunnelState.Failed,
                    mode,
                    nameof(TunnelFailureKind.Internal),
                    "Disconnect cleanup failed; automatic cleanup will retry.");
                throw CheckFailure(nameof(TunnelFailureKind.Internal), "Disconnect cleanup failed. " + ex.GetType().Name);
            }

            _disconnectPendingCleanup = false;
            await ConnectSelectedWithFallbackAsync(server, mode, epoch, operationToken).ConfigureAwait(false);
        }
        finally
        {
            if (lockTaken)
            {
                _operationLock.Release();
            }

            UnregisterCancelableOperation(operationCts);
        }
    }

    /// <summary>
    /// Tries the server selected by the user first. If it fails a real connection verification
    /// (dead/flaky public server, broken transport, etc.), falls back to a short list of servers
    /// whose latest real check completed HTTP 204 through the tunnel. Manual selection keeps
    /// priority; fallback only happens after the selected server has actually failed.
    /// </summary>
    private async Task ConnectSelectedWithFallbackAsync(
        ServerConfig selected,
        VpnConnectionMode mode,
        long epoch,
        CancellationToken operationToken)
    {
        try
        {
            await ConnectCoreAsync(selected, mode, operationToken, epoch).ConfigureAwait(false);
            return;
        }
        catch (Exception firstFailure) when (ShouldFailOver(firstFailure) && !operationToken.IsCancellationRequested)
        {
            if (await TryConnectViaFallbackPoolAsync(
                    selected,
                    firstFailure,
                    mode,
                    epoch,
                    automaticRecovery: false,
                    operationToken).ConfigureAwait(false))
            {
                return;
            }

            _runtimeFailoverCandidates = [];
            var firstCode = firstFailure is VpnConnectionException failureConnectionException
                ? failureConnectionException.Code
                : nameof(TunnelFailureKind.Internal);
            SetState(TunnelState.Failed, mode, selected, firstCode, SensitiveDataSanitizer.Sanitize(firstFailure.Message));
            throw;
        }
    }

    /// <summary>
    /// Probes the ranked fallback pool in small live chunks and connects only to servers that
    /// just completed HTTP 204. Returns true when a fallback connection was established.
    /// </summary>
    private async Task<bool> TryConnectViaFallbackPoolAsync(
        ServerConfig failedServer,
        Exception failure,
        VpnConnectionMode mode,
        long epoch,
        bool automaticRecovery,
        CancellationToken operationToken)
    {
        var candidates = await LoadFallbackCandidatesAsync(failedServer, operationToken).ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return false;
        }

        var firstReason = failure is VpnConnectionException connectionException
            ? connectionException.Code
            : failure.GetType().Name;
        var attempts = 0;
        var elapsed = Stopwatch.StartNew();

        // Latest checks may be hours old: right before switching, confirm the shortlist with
        // real per-server probes in small parallel chunks and try only servers that actually
        // completed HTTP 204. Stop probing as soon as a chunk yields a working connection,
        // and keep the whole failover inside a bounded budget so a long tail of dead public
        // servers cannot hang Connect.
        for (var candidateIndex = 0;
             candidateIndex < candidates.Count && attempts < MaxFallbackConnectAttempts && elapsed.Elapsed < FallbackTotalBudget;
             candidateIndex += FallbackProbeChunkSize)
        {
            var remainingProbeBudget = FallbackProbeBudget - elapsed.Elapsed;
            if (remainingProbeBudget <= TimeSpan.Zero)
            {
                break;
            }

            var chunk = candidates.Skip(candidateIndex).Take(FallbackProbeChunkSize).ToList();
            IReadOnlyList<CheckResult> liveResults;
            using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(operationToken))
            {
                probeCts.CancelAfter(remainingProbeBudget);
                try
                {
                    liveResults = await _serverCheckGate.RunForegroundAsync(
                        token => _bulkServerChecker.CheckManyAsync(chunk, token),
                        probeCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (operationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    // Probe budget elapsed; report the original verification failure below.
                    break;
                }
            }

            await PersistFallbackChecksAsync(liveResults, operationToken).ConfigureAwait(false);

            var resultsById = liveResults.ToDictionary(static result => result.ServerId, StringComparer.OrdinalIgnoreCase);
            var verified = chunk
                .Where(candidate => resultsById.TryGetValue(candidate.Id, out var result)
                    && result.Success
                    && result.ProxyHttp204Connected
                    && result.HttpStatus == 204)
                .Take(MaxFallbackConnectAttempts)
                .ToList();
            if (verified.Count == 0)
            {
                continue;
            }

            Publish(IpcEvents.Failover, new
            {
                Message = automaticRecovery
                    ? "Tunnel health recovery is probing live-verified fallback servers."
                    : "Selected server failed real verification; trying live-verified fallback servers.",
                FailedServerId = failedServer.Id,
                NextServerId = verified[0].Id,
                Attempt = attempts + 1,
                Reason = firstReason,
                VerifiedCandidates = verified.Count,
            });

            for (var index = 0; index < verified.Count; index++)
            {
                if (attempts >= MaxFallbackConnectAttempts || elapsed.Elapsed >= FallbackTotalBudget)
                {
                    break;
                }

                operationToken.ThrowIfCancellationRequested();
                attempts++;
                var candidate = verified[index];
                try
                {
                    await ConnectCoreAsync(candidate, mode, operationToken, epoch).ConfigureAwait(false);
                    _runtimeFailoverCandidates = verified.Skip(index + 1).ToList();
                    Publish(IpcEvents.Failover, new
                    {
                        Message = automaticRecovery
                            ? "Tunnel restored via a live-verified fallback server."
                            : "Connected via a live-verified fallback server after the selected server failed verification.",
                        FailedServerId = failedServer.Id,
                        ConnectedServerId = candidate.Id,
                        FailedAttempts = attempts,
                        Reason = firstReason,
                    });
                    return true;
                }
                catch (OperationCanceledException) when (operationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception candidateFailure) when (ShouldFailOver(candidateFailure))
                {
                    var next = index + 1 < verified.Count
                        && attempts < MaxFallbackConnectAttempts
                        && elapsed.Elapsed < FallbackTotalBudget
                        ? verified[index + 1]
                        : null;
                    Publish(IpcEvents.Failover, new
                    {
                        Message = next is null
                            ? "Fallback server failed real verification; probing the next candidates."
                            : "Fallback server failed real verification; trying the next live-verified server.",
                        FailedServerId = candidate.Id,
                        NextServerId = next?.Id,
                        Attempt = attempts,
                        Reason = candidateFailure is VpnConnectionException candidateConnectionException
                            ? candidateConnectionException.Code
                            : candidateFailure.GetType().Name,
                    });
                }
            }
        }

        _runtimeFailoverCandidates = [];
        return false;
    }

    private async Task PersistFallbackChecksAsync(
        IReadOnlyList<CheckResult> results,
        CancellationToken cancellationToken)
    {
        if (results.Count == 0)
        {
            return;
        }

        try
        {
            await _checkRepository.AddResultsAsync(results, cancellationToken).ConfigureAwait(false);
            NotifyServersUpdated();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The fallback connection must not depend on persisting fresh diagnostics.
        }
    }

    private async Task<IReadOnlyList<ServerConfig>> LoadFallbackCandidatesAsync(
        ServerConfig failedServer,
        CancellationToken cancellationToken)
    {
        await _serverRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await _checkRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var servers = await _serverRepository.ListServersAsync(new ServerFilter { Enabled = true }, cancellationToken).ConfigureAwait(false);
        var latestChecks = (await _checkRepository.GetLatestResultsAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(static check => check.ServerId, StringComparer.OrdinalIgnoreCase);
        return ConnectionFallbackPlanner.SelectCandidates(
            failedServer,
            servers,
            latestChecks,
            DateTimeOffset.UtcNow,
            maxCandidates: FallbackProbePoolSize);
    }

    public async Task ConnectBestAsync(
        ConnectBestFilter? filter = null,
        VpnConnectionMode mode = VpnConnectionMode.Tunnel,
        bool checkServers = true,
        CancellationToken cancellationToken = default)
    {
        var epoch = Volatile.Read(ref _operationEpoch);
        using var operationCts = RegisterCancelableOperation(cancellationToken);
        var operationToken = operationCts.Token;
        var lockTaken = false;
        try
        {
            await _operationLock.WaitAsync(operationToken).ConfigureAwait(false);
            lockTaken = true;
            if (epoch != Volatile.Read(ref _operationEpoch))
            {
                throw new OperationCanceledException(operationToken);
            }

            // Covers the gate wait, the live probe pass and all connect attempts, so a sparse
            // public pool cannot keep "Connect best" busy for minutes on end.
            var connectWatch = Stopwatch.StartNew();
            _runtimeFailoverCandidates = [];
            _disconnectPendingCleanup = false;
            SetState(TunnelState.Checking, mode, errorCode: null, errorMessage: null);
            var result = checkServers
                ? await _serverCheckGate.RunForegroundAsync(
                    token => _connectBest.FindBestAsync(filter, checkServers: true, token),
                    operationToken).ConfigureAwait(false)
                : await _connectBest.FindBestAsync(filter, checkServers: false, operationToken).ConfigureAwait(false);
            if (result.BestServer is null)
            {
                throw CheckFailure(nameof(TunnelFailureKind.ServerCheckFailed), "No working server matched the filters.");
            }

            var candidates = (result.FailoverOrder.Count > 0
                    ? result.FailoverOrder.Select(static item => item.Server)
                    : [result.BestServer])
                .Where(static server => server.IsEnabled)
                .DistinctBy(static server => server.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // BestServer is guaranteed reachable; keep it first if an older checker omitted FailoverOrder.
            if (candidates.Count == 0)
            {
                candidates.Add(result.BestServer);
            }

            await DisconnectCoreAsync().ConfigureAwait(false);
            _disconnectPendingCleanup = false;
            var attempts = 0;
            Exception? lastException = null;
            for (var attempt = 0; attempt < candidates.Count; attempt++)
            {
                var server = candidates[attempt];
                attempts++;
                try
                {
                    await ConnectCoreAsync(server, mode, operationToken, epoch).ConfigureAwait(false);
                    _runtimeFailoverCandidates = candidates.Skip(attempt + 1).Take(8).ToList();
                    if (attempt > 0)
                    {
                        Publish(IpcEvents.Failover, new
                        {
                            Message = "Connected after automatic failover.",
                            FailedAttempts = attempt,
                            ConnectedServerId = server.Id,
                            Reason = lastException is VpnConnectionException vpn ? vpn.Code : lastException?.GetType().Name,
                        });
                    }

                    return;
                }
                catch (OperationCanceledException) when (operationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                    var canFailOver = ShouldFailOver(ex);
                    var withinBudget = attempts < MaxConnectBestAttempts && connectWatch.Elapsed < ConnectBestTotalBudget;
                    var next = canFailOver && withinBudget && attempt + 1 < candidates.Count ? candidates[attempt + 1] : null;
                    Publish(IpcEvents.Failover, new
                    {
                        Message = next is null
                            ? "Automatic failover stopped: attempt or time budget exhausted."
                            : "Server connection failed; trying the next ranked server.",
                        FailedServerId = server.Id,
                        NextServerId = next?.Id,
                        Attempt = attempt + 1,
                        Reason = ex is VpnConnectionException connectionException ? connectionException.Code : ex.GetType().Name,
                    });

                    if (next is null)
                    {
                        throw;
                    }
                }
            }

            throw lastException ?? CheckFailure(nameof(TunnelFailureKind.ServerCheckFailed), "No working server matched the filters.");
        }
        catch (OperationCanceledException) when (epoch != Volatile.Read(ref _operationEpoch))
        {
            // Superseded by Disconnect/another operation; clean leftovers quietly and let the newer operation own state.
            if (lockTaken)
            {
                try
                {
                    await DisconnectCoreAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Preserve cancellation; cleanup loop retries.
                }
            }

            throw;
        }
        catch (Exception ex)
        {
            // ConnectCoreAsync performs rollback; ConnectBestAsync also cleans up failures before ConnectCoreAsync starts.
            var cleanupFailed = false;
            if (lockTaken && _status.State != TunnelState.Disconnected)
            {
                try
                {
                    await DisconnectCoreAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Preserve original failure; automatic cleanup retries leftovers.
                    cleanupFailed = true;
                }
            }

            if (lockTaken && epoch == Volatile.Read(ref _operationEpoch))
            {
                if (cleanupFailed)
                {
                    _disconnectPendingCleanup = true;
                    SetState(
                        TunnelState.Failed,
                        mode,
                        nameof(TunnelFailureKind.Internal),
                        "Disconnect cleanup failed; automatic cleanup will retry.");
                }
                else
                {
                    var failure = ex as VpnConnectionException;
                    var code = ex is OperationCanceledException
                        ? nameof(TunnelFailureKind.Canceled)
                        : failure?.Code ?? nameof(TunnelFailureKind.Internal);
                    var message = ex is OperationCanceledException
                        ? "Connection canceled."
                        : failure is not null
                            ? SensitiveDataSanitizer.Sanitize(failure.Message)
                            : "VPN connection failed. Check sanitized logs.";
                    SetState(TunnelState.Failed, mode, code, message);
                }
            }

            throw;
        }
        finally
        {
            if (lockTaken)
            {
                _operationLock.Release();
            }

            UnregisterCancelableOperation(operationCts);
        }
    }

    public async Task<SplitTunnelUpdateResult> UpdateSplitTunnelingAsync(bool restartIfRequired = true, CancellationToken cancellationToken = default)
    {
        var epoch = Volatile.Read(ref _operationEpoch);
        using var operationCts = RegisterCancelableOperation(cancellationToken);
        var operationToken = operationCts.Token;
        var lockTaken = false;
        try
        {
            await _operationLock.WaitAsync(operationToken).ConfigureAwait(false);
            lockTaken = true;
            if (epoch != Volatile.Read(ref _operationEpoch))
            {
                throw new OperationCanceledException(operationToken);
            }

            if (!_core.IsRunning || _currentServer is null)
            {
                return new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.NotConnected };
            }

            var previous = _currentSplitTunneling;
            var next = await LoadSplitTunnelingAsync(operationToken).ConfigureAwait(false);
            var external = next.PreferExternalRuleSets && !string.IsNullOrWhiteSpace(next.RuleSetDirectory);
            if (external && next.Enabled && next.Profile.Enabled)
            {
                SplitTunnelRuleSetWriter.Write(next.RuleSetDirectory!, next.Profile);
            }

            if (SplitTunnelingRenderer.StructuralSignature(previous) == SplitTunnelingRenderer.StructuralSignature(next))
            {
                _currentSplitTunneling = next;
                Publish(IpcEvents.RulesUpdated, BuildStatusSnapshot());
                return new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart, ExistingConnectionsPreserved = true };
            }

            if (!restartIfRequired)
            {
                return new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.RestartRequired, ExistingConnectionsPreserved = false };
            }

            var server = _currentServer;
            var mode = _status.Mode;
            await DisconnectCoreAsync().ConfigureAwait(false);
            await ConnectCoreAsync(server, mode, operationToken, epoch).ConfigureAwait(false);
            return new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.RestartedConnectionsReset, ExistingConnectionsPreserved = false };
        }
        finally
        {
            if (lockTaken)
            {
                _operationLock.Release();
            }

            UnregisterCancelableOperation(operationCts);
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        // Cancel any in-flight connect/check/health operation and invalidate queued operations
        // so the disconnect can acquire the lock promptly instead of sticking behind them.
        Interlocked.Increment(ref _operationEpoch);
        CancelActiveOperations();
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_status.State == TunnelState.Disconnected && !_core.IsRunning && _proxyApplication is null)
            {
                return;
            }

            await StopTrafficSamplerAsync().ConfigureAwait(false);
            SetState(TunnelState.Disconnecting, _status.Mode, errorCode: null, errorMessage: null);
            try
            {
                await DisconnectCoreAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _disconnectPendingCleanup = true;
                _runtimeFailoverCandidates = [];
                SetState(
                    TunnelState.Failed,
                    _status.Mode,
                    nameof(TunnelFailureKind.Internal),
                    "Disconnect cleanup failed; automatic cleanup will retry.");
                throw CheckFailure(nameof(TunnelFailureKind.Internal), "Disconnect cleanup failed. " + ex.GetType().Name);
            }

            _disconnectPendingCleanup = false;
            _runtimeFailoverCandidates = [];
            SetState(TunnelState.Disconnected, _status.Mode, errorCode: null, errorMessage: null);
        }
        finally
        {
            _operationLock.Release();
        }
    }

    /// <summary>
    /// Removes leftovers of failed or interrupted tunnel sessions without touching the server list.
    /// Runs only while no tunnel is active and serializes with connect/disconnect under the operation lock.
    /// </summary>
    public async Task<bool> CleanupStaleSessionAsync(CancellationToken cancellationToken = default)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_status.State is not (TunnelState.Disconnected or TunnelState.Failed))
            {
                return false;
            }

            var cleanupEpoch = Volatile.Read(ref _operationEpoch);
            var hadResiduals = _core.IsRunning || _proxyApplication is not null;
            var cleaned = false;

            if (hadResiduals)
            {
                try
                {
                    await DisconnectCoreAsync().ConfigureAwait(false);
                    cleaned = true;
                }
                catch
                {
                    // Keep the residual state Failed; the next supervision cycle retries cleanup.
                    _disconnectPendingCleanup = true;
                    _runtimeFailoverCandidates = [];
                    SetState(
                        TunnelState.Failed,
                        _status.Mode,
                        nameof(TunnelFailureKind.Internal),
                        "Disconnect cleanup failed; automatic cleanup will retry.");
                    return false;
                }

                _disconnectPendingCleanup = false;
                _runtimeFailoverCandidates = [];
                if (cleanupEpoch == Volatile.Read(ref _operationEpoch))
                {
                    SetState(TunnelState.Disconnected, _status.Mode, errorCode: null, errorMessage: null);
                }
            }
            else
            {
                // No live tunnel process/proxy for a Disconnected/Failed session: remove stale temp files
                // and any leftover recovery journal. A normal Failed session keeps its error state;
                // only a previously failed disconnect is completed to Disconnected once residuals are gone.
                cleaned |= _core.CleanupStaleRuntimeFiles();
                var hadJournal = _recovery.HasPendingJournal;
                var recoveryCleared = !hadJournal || await TryClearRecoveryAsync(cancellationToken).ConfigureAwait(false);
                cleaned |= hadJournal && recoveryCleared;
                if (_disconnectPendingCleanup && recoveryCleared)
                {
                    _disconnectPendingCleanup = false;
                    if (cleanupEpoch == Volatile.Read(ref _operationEpoch))
                    {
                        SetState(TunnelState.Disconnected, _status.Mode, errorCode: null, errorMessage: null);
                    }
                }
            }

            return cleaned;
        }
        finally
        {
            _operationLock.Release();
        }
    }

    private async Task<bool> TryClearRecoveryAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _recovery.ClearAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public async Task RestoreKillSwitchAsync(CancellationToken cancellationToken = default)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_killSwitchEnabled)
            {
                await ApplyKillSwitchAsync(server: null, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _killSwitch.SetEnabledAsync(enabled: false, new KillSwitchContext(), cancellationToken).ConfigureAwait(false);
            }

            _status = _status with { KillSwitch = _killSwitchEnabled };
            Publish(IpcEvents.StatusChanged, BuildStatusSnapshot());
        }
        finally
        {
            _operationLock.Release();
        }
    }

    public async Task SetKillSwitchAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (enabled)
            {
                try
                {
                    var context = await CreateKillSwitchContextAsync(_currentServer, cancellationToken).ConfigureAwait(false);
                    await _killSwitch.SetEnabledAsync(enabled: true, context, cancellationToken).ConfigureAwait(false);
                    _killSwitchEnabled = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _killSwitchEnabled = false;
                    try
                    {
                        await _killSwitch.SetEnabledAsync(enabled: false, new KillSwitchContext(), CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Caller must not claim kill switch is active; no unsafe global reset is attempted.
                    }

                    throw CheckFailure(nameof(TunnelFailureKind.RouteOrDnsFailed), "Kill switch could not be enabled. No traffic filters were reported active. " + ex.GetType().Name);
                }
                catch
                {
                    _killSwitchEnabled = false;
                    throw CheckFailure(nameof(TunnelFailureKind.RouteOrDnsFailed), "Kill switch could not be enabled. Operation was canceled.");
                }
            }
            else
            {
                try
                {
                    await _killSwitch.SetEnabledAsync(enabled: false, new KillSwitchContext(), cancellationToken).ConfigureAwait(false);
                    _killSwitchEnabled = false;
                }
                catch (Exception ex)
                {
                    throw CheckFailure(nameof(TunnelFailureKind.RouteOrDnsFailed), "Kill switch could not be disabled. Owned filters may still be active. " + ex.GetType().Name);
                }
            }

            _status = _status with { KillSwitch = _killSwitchEnabled };
            Publish(IpcEvents.StatusChanged, BuildStatusSnapshot());
        }
        finally
        {
            _operationLock.Release();
        }
    }

    private async Task ApplyKillSwitchAsync(ServerConfig? server, CancellationToken cancellationToken)
    {
        var context = await CreateKillSwitchContextAsync(server, cancellationToken).ConfigureAwait(false);
        await _killSwitch.SetEnabledAsync(enabled: true, context, CancellationToken.None).ConfigureAwait(false);
    }

    public RuntimeHealthState GetRuntimeHealthState()
    {
        return new RuntimeHealthState
        {
            Enabled = _runtimeHealthEnabled,
            ProbeIntervalSeconds = (int)_runtimeHealthOptions.ProbeInterval.TotalSeconds,
            ProbeTimeoutSeconds = (int)_runtimeHealthOptions.ProbeTimeout.TotalSeconds,
            FailureThreshold = _runtimeHealthOptions.FailureThreshold,
            ConsecutiveFailures = _healthTracker.ConsecutiveFailures,
            LastProbeHealthy = _lastHealthProbeHealthy,
            LastProbeAt = _lastHealthCheckAt,
            FailoverCandidates = _runtimeFailoverCandidates.Count,
        };
    }

    public async Task SetRuntimeHealthAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_runtimeHealthEnabled == enabled)
            {
                return;
            }

            try
            {
                RuntimeHealthStateStore.WriteEnabled(enabled);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw CheckFailure(
                    nameof(TunnelFailureKind.Internal),
                    "Runtime health setting could not be persisted. " + ex.GetType().Name);
            }

            _runtimeHealthEnabled = enabled;
            _healthTracker.Reset();
            if (!enabled)
            {
                _lastHealthProbeHealthy = null;
                _lastHealthCheckAt = null;
            }

            Publish(IpcEvents.Health, new
            {
                Message = enabled
                    ? "Runtime tunnel health supervision enabled."
                    : "Runtime tunnel health supervision disabled.",
                Healthy = _lastHealthProbeHealthy,
                Enabled = _runtimeHealthEnabled,
                CheckedAt = DateTimeOffset.UtcNow,
            });
        }
        finally
        {
            _operationLock.Release();
        }
    }

    /// <summary>
    /// One supervised probe of the active tunnel. Called by <see cref="ConnectionHealthMonitor"/>.
    /// The operation lock serializes the probe and any resulting failover with user commands.
    /// </summary>
    public async Task RunHealthCheckAsync(CancellationToken cancellationToken = default)
    {
        if (!_runtimeHealthEnabled)
        {
            return;
        }

        var epoch = Volatile.Read(ref _operationEpoch);
        using var operationCts = RegisterCancelableOperation(cancellationToken);
        var operationToken = operationCts.Token;
        var lockTaken = false;
        try
        {
            await _operationLock.WaitAsync(operationToken).ConfigureAwait(false);
            lockTaken = true;
            if (epoch != Volatile.Read(ref _operationEpoch) || !_runtimeHealthEnabled)
            {
                return;
            }

            if (_status.State != TunnelState.Connected || _runtimeProbeProxy is null || _currentServer is null)
            {
                _healthTracker.Reset();
                return;
            }

            var connectionId = _connectionId;
            if (!_core.IsRunning)
            {
                _lastHealthCheckAt = DateTimeOffset.UtcNow;
                _lastHealthProbeHealthy = false;
                _healthTracker.Reset();
                for (var i = 0; i < _runtimeHealthOptions.FailureThreshold; i++)
                {
                    _healthTracker.RegisterProbe(false, _runtimeHealthOptions.FailureThreshold);
                }

                Publish(IpcEvents.Health, new
                {
                    Message = "Tunnel core exited; restoring connectivity.",
                    Healthy = false,
                    ConsecutiveFailures = _healthTracker.ConsecutiveFailures,
                    FailureThreshold = _runtimeHealthOptions.FailureThreshold,
                    CheckedAt = _lastHealthCheckAt,
                    FailureKind = "CoreExited",
                });
                await RecoverFromHealthFailureAsync(connectionId, epoch, operationToken).ConfigureAwait(false);
                return;
            }

            var wasHealthy = _lastHealthProbeHealthy;
            var probe = await ProbeVerificationTargetsAsync(
                _runtimeProbeProxy,
                _runtimeHealthOptions.ProbeTimeout,
                operationToken).ConfigureAwait(false);
            if (epoch != Volatile.Read(ref _operationEpoch))
            {
                return;
            }

            var healthy = probe.IsHttp204;
            _lastHealthCheckAt = DateTimeOffset.UtcNow;
            _lastHealthProbeHealthy = healthy;
            var recoveryTriggered = _healthTracker.RegisterProbe(healthy, _runtimeHealthOptions.FailureThreshold);

            if (healthy)
            {
                if (wasHealthy == false)
                {
                    Publish(IpcEvents.Health, new
                    {
                        Message = "Tunnel health restored.",
                        Healthy = true,
                        ConsecutiveFailures = 0,
                        FailureThreshold = _runtimeHealthOptions.FailureThreshold,
                        CheckedAt = _lastHealthCheckAt,
                        LatencyMs = probe.LatencyMs,
                    });
                }

                return;
            }

            Publish(IpcEvents.Health, new
            {
                Message = "Tunnel health probe failed ("
                    + _healthTracker.ConsecutiveFailures.ToString(CultureInfo.InvariantCulture)
                    + "/"
                    + _runtimeHealthOptions.FailureThreshold.ToString(CultureInfo.InvariantCulture)
                    + ").",
                Healthy = false,
                ConsecutiveFailures = _healthTracker.ConsecutiveFailures,
                FailureThreshold = _runtimeHealthOptions.FailureThreshold,
                CheckedAt = _lastHealthCheckAt,
                LatencyMs = probe.LatencyMs,
                FailureKind = probe.FailureKind.ToString(),
            });

            if (!recoveryTriggered)
            {
                return;
            }

            await RecoverFromHealthFailureAsync(connectionId, epoch, operationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (operationToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Disconnect/connect canceled the supervision cycle; the next state is set by that operation.
        }
        finally
        {
            if (lockTaken)
            {
                _operationLock.Release();
            }

            UnregisterCancelableOperation(operationCts);
        }
    }

    private async Task RecoverFromHealthFailureAsync(string? connectionId, long operationEpoch, CancellationToken cancellationToken)
    {
        // The connection may have been replaced between the probe decision and lock acquisition,
        // although normally both happen under the same lock.
        if (_connectionId != connectionId || _status.State != TunnelState.Connected || _currentServer is null)
        {
            _healthTracker.Reset();
            return;
        }

        var failedServer = _currentServer;
        var mode = _status.Mode;
        var candidates = _runtimeFailoverCandidates;
        _healthTracker.Reset();

        var attempts = (candidates.Count > 0 ? candidates : [failedServer])
            .Take(_runtimeHealthOptions.MaxFailoverAttempts)
            .ToList();

        SetState(
            TunnelState.Reconnecting,
            mode,
            nameof(TunnelFailureKind.VerificationFailed),
            "Tunnel health probe failed; restoring connectivity.");

        Publish(IpcEvents.Failover, new
        {
            Message = candidates.Count > 0
                ? "Tunnel health check failed; switching to the next ranked server."
                : "Tunnel health check failed; reconnecting to the current server.",
            FailedServerId = failedServer.Id,
            NextServerId = attempts.FirstOrDefault()?.Id,
            Attempt = 1,
            Reason = nameof(TunnelFailureKind.VerificationFailed),
        });

        try
        {
            await DisconnectCoreAsync().ConfigureAwait(false);

            Exception? lastException = null;
            for (var attempt = 0; attempt < attempts.Count; attempt++)
            {
                var server = attempts[attempt];
                try
                {
                    await ConnectCoreAsync(server, mode, cancellationToken, operationEpoch).ConfigureAwait(false);
                    _runtimeFailoverCandidates = candidates.Skip(attempt + 1).ToList();
                    Publish(IpcEvents.Failover, new
                    {
                        Message = candidates.Count > 0
                            ? "Tunnel restored after automatic failover."
                            : "Tunnel restored after automatic reconnect.",
                        ConnectedServerId = server.Id,
                        FailedServerId = failedServer.Id,
                        FailedAttempts = attempt + 1,
                        Reason = nameof(TunnelFailureKind.VerificationFailed),
                    });
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                    var canFailOver = ShouldFailOver(ex);
                    var next = canFailOver && attempt + 1 < attempts.Count ? attempts[attempt + 1] : null;
                    Publish(IpcEvents.Failover, new
                    {
                        Message = next is null
                            ? "Automatic reconnect exhausted all available servers."
                            : "Automatic reconnect failed; trying the next ranked server.",
                        FailedServerId = server.Id,
                        NextServerId = next?.Id,
                        Attempt = attempt + 1,
                        Reason = ex is VpnConnectionException connectionException ? connectionException.Code : ex.GetType().Name,
                    });

                    if (next is null)
                    {
                        break;
                    }
                }
            }

            _runtimeFailoverCandidates = [];
            if (lastException is not null && ShouldFailOver(lastException))
            {
                // The short runtime list from the previous failover is exhausted (or empty).
                // Probe the ranked fallback pool again so automatic recovery has the same live
                // verification chance as a manual connect instead of giving up on stale rows.
                if (await TryConnectViaFallbackPoolAsync(
                        failedServer,
                        lastException,
                        mode,
                        operationEpoch,
                        automaticRecovery: true,
                        cancellationToken).ConfigureAwait(false))
                {
                    return;
                }
            }

            var failure = lastException as VpnConnectionException;
            SetState(
                TunnelState.Failed,
                mode,
                failedServer,
                failure?.Code ?? nameof(TunnelFailureKind.VerificationFailed),
                "Tunnel health check failed and connectivity could not be restored automatically.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Cleanup or state transition failed unexpectedly; do not leave the tunnel stuck in Reconnecting.
            _runtimeFailoverCandidates = [];
            _healthTracker.Reset();
            SetState(
                TunnelState.Failed,
                mode,
                ex is VpnConnectionException connectionException ? connectionException.Code : nameof(TunnelFailureKind.Internal),
                "Tunnel health recovery failed unexpectedly.");
            PublishError(ex.GetType().Name, ex.Message);
        }
    }

    private async Task<KillSwitchContext> CreateKillSwitchContextAsync(ServerConfig? server, CancellationToken cancellationToken)
    {
        var serverAddresses = new List<IPAddress>();
        if (server is not null)
        {
            var host = server.Host.Trim().Trim('[', ']');
            if (IPAddress.TryParse(host, out var literalAddress))
            {
                serverAddresses.Add(literalAddress);
            }
            else
            {
                try
                {
                    serverAddresses.AddRange(await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false));
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
                {
                    // Kill switch remains fail-closed; VPN reconnect may require disabling it if DNS cannot resolve the server.
                    _ = ex;
                }
            }
        }

        return new KillSwitchContext
        {
            VpnServerAddresses = serverAddresses
                .Where(static address => address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                .Distinct()
                .ToList(),
            TunnelAddresses =
            [
                IPAddress.Parse("172.19.0.1"),
                IPAddress.Parse("fdfe:dcba:9876::1"),
            ],
            AdapterName = _renderOptions.AdapterName,
        };
    }

    private async Task ConnectCoreAsync(
        ServerConfig server,
        VpnConnectionMode mode,
        CancellationToken cancellationToken,
        long operationEpoch = 0)
    {
        var connectionId = Guid.NewGuid().ToString("N");
        await StopTrafficSamplerAsync().ConfigureAwait(false);
        lock (_trafficSync)
        {
            _connectionId = connectionId;
            _currentServer = server;
            _sessionDownloadBytes = 0;
            _sessionUploadBytes = 0;
            _downloadKbps = 0;
            _uploadKbps = 0;
        }

        _connectedAt = null;
        _proxyApplication = null;

        bool Superseded() => operationEpoch != 0 && operationEpoch != Volatile.Read(ref _operationEpoch);

        var stage = "startup";
        var connectWatch = Stopwatch.StartNew();
        if (_logger is not null)
        {
            LogConnectStarted(_logger, server.Id, server.Protocol, mode);
        }

        RecordConnectionLog($"Connect started: server={ShortId(server.Id)} protocol={server.Protocol} mode={mode}");

        try
        {
            stage = "admin-check";
            if (mode == VpnConnectionMode.Tunnel && !IsAdministrator())
            {
                throw CheckFailure(nameof(TunnelFailureKind.AdminRequired), "Administrator permissions are required for TUN/Wintun, routes and DNS.");
            }

            stage = "kill-switch";
            if (_killSwitchEnabled)
            {
                await ApplyKillSwitchAsync(server, cancellationToken).ConfigureAwait(false);
            }

            SetState(TunnelState.Checking, mode, server, errorCode: null, errorMessage: null);
            SetState(TunnelState.Connecting, mode, server, errorCode: null, errorMessage: null);

            stage = "prepare-config";
            var renderOptions = _renderOptions with
            {
                Mode = mode,
                AdapterName = _renderOptions.AdapterName,
                BlockIpv6 = _renderOptions.BlockIpv6,
                DnsLeakProtection = _renderOptions.DnsLeakProtection,
                StrictRoute = _renderOptions.StrictRoute,
                LanBypass = _renderOptions.LanBypass,
                LocalProxyPort = _renderOptions.LocalProxyPort,
                LocalProxyListen = _renderOptions.LocalProxyListen,
                Dns = _renderOptions.Dns with { BlockIpv6 = _renderOptions.BlockIpv6 },
                SplitTunneling = await LoadSplitTunnelingAsync(cancellationToken).ConfigureAwait(false),
            };
            _currentSplitTunneling = renderOptions.SplitTunneling;
            if (_currentSplitTunneling.Enabled && _currentSplitTunneling.Profile.Enabled)
            {
                if (_currentSplitTunneling.PreferExternalRuleSets && !string.IsNullOrWhiteSpace(_currentSplitTunneling.RuleSetDirectory))
                {
                    SplitTunnelRuleSetWriter.Write(_currentSplitTunneling.RuleSetDirectory, _currentSplitTunneling.Profile);
                }
            }

            var verificationPort = mode == VpnConnectionMode.Tunnel ? GetFreeLoopbackPort() : (int?)null;
            var clashApiPort = GetFreeLoopbackPort();
            var clashApiSecret = Guid.NewGuid().ToString("N");
            stage = "render-config";
            var config = SingBoxConfigRenderer.Render(server, renderOptions with
            {
                VerificationProxyPort = verificationPort,
                ClashApiPort = clashApiPort,
                ClashApiSecret = clashApiSecret,
            });

            stage = "recovery-journal";
            var journal = new RecoveryJournal
            {
                ConnectionId = _connectionId,
                Mode = mode,
                StartedAt = DateTimeOffset.UtcNow,
                ServerId = server.Id,
                AdapterName = renderOptions.AdapterName,
                SingBoxOwnedTunnel = mode == VpnConnectionMode.Tunnel,
            };
            await _recovery.SaveAsync(journal, cancellationToken).ConfigureAwait(false);

            stage = "core-start";
            await _core.StartAsync(config, requireWintun: mode == VpnConnectionMode.Tunnel, cancellationToken: cancellationToken).ConfigureAwait(false);
            stage = "recovery-journal";
            journal = journal with
            {
                CoreProcessId = _core.ProcessId,
                CoreExecutablePath = _core.ExecutablePath,
            };
            await _recovery.SaveAsync(journal, cancellationToken).ConfigureAwait(false);
            stage = "core-ready";
            await WaitForCoreReadyAsync(cancellationToken).ConfigureAwait(false);
            stage = "tun-route";
            if (mode == VpnConnectionMode.Tunnel)
            {
                await WaitForTunRouteAsync(renderOptions.AdapterName, cancellationToken).ConfigureAwait(false);
            }

            stage = "verification";
            ProxyHttpCheckResult verification;
            Uri? probeProxy;
            if (mode == VpnConnectionMode.SystemProxy)
            {
                probeProxy = new Uri($"http://{renderOptions.LocalProxyListen}:{renderOptions.LocalProxyPort}");
                verification = await WaitForVerificationAsync(probeProxy, directThroughTunnel: false, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // The loopback inbound proves the proxy outbound works even if TUN routes are still settling.
                probeProxy = verificationPort is int port
                    ? new Uri($"http://{renderOptions.LocalProxyListen}:{port}")
                    : null;
                verification = await WaitForVerificationAsync(probeProxy, directThroughTunnel: probeProxy is null, cancellationToken).ConfigureAwait(false);
            }

            if (!verification.IsHttp204)
            {
                var reason = !string.IsNullOrWhiteSpace(verification.ErrorSanitized)
                    ? verification.ErrorSanitized
                    : verification.FailureKind == CheckFailureKind.UnexpectedStatus
                        ? $"Verification returned HTTP {verification.HttpStatus}, expected HTTP 204."
                        : "Real verification request through VPN failed.";
                throw CheckFailure(nameof(TunnelFailureKind.VerificationFailed), reason);
            }

            stage = "system-proxy";
            if (mode == VpnConnectionMode.SystemProxy)
            {
                _proxyApplication = WindowsSystemProxyManager.ApplyLoopbackProxy(renderOptions.LocalProxyListen, renderOptions.LocalProxyPort);
                await _recovery.SaveAsync(journal with { ProxyApplication = _proxyApplication }, cancellationToken).ConfigureAwait(false);
            }

            stage = "connected";
            _connectedAt = DateTimeOffset.UtcNow;
            _runtimeProbeProxy = probeProxy;
            _healthTracker.Reset();
            _lastHealthProbeHealthy = true;
            _lastHealthCheckAt = _connectedAt;
            ConnectionStatus connectedSnapshot;
            lock (_trafficSync)
            {
                _status = _status with
                {
                    State = TunnelState.Connected,
                    Mode = mode,
                    ServerId = server.Id,
                    ServerName = server.DisplayName,
                    Country = server.Country,
                    PingMs = verification.LatencyMs,
                    ConnectedAt = _connectedAt,
                    ErrorCode = null,
                    ErrorMessage = null,
                };
                connectedSnapshot = BuildStatusLocked();
            }

            Publish(IpcEvents.StatusChanged, connectedSnapshot);
            StartTrafficSampler(
                new Uri($"http://127.0.0.1:{clashApiPort}/connections", UriKind.Absolute),
                clashApiSecret,
                connectionId);
            RecordConnectionLog($"Connect completed: server={ShortId(server.Id)} mode={mode} latency={verification.LatencyMs}ms elapsed={connectWatch.ElapsedMilliseconds}ms");
            if (_logger is not null)
            {
                LogConnectCompleted(_logger, server.Id, mode, connectWatch.ElapsedMilliseconds, verification.LatencyMs);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RecordConnectionLog($"Connect canceled at stage {stage}.");
            if (_logger is not null)
            {
                LogConnectCanceled(_logger, stage);
            }

            await RollbackQuietlyAsync(stage).ConfigureAwait(false);
            if (!Superseded())
            {
                SetState(TunnelState.Failed, mode, nameof(TunnelFailureKind.Canceled), "Connection canceled.");
            }

            throw;
        }
        catch (Exception ex)
        {
            var connectionException = ex as VpnConnectionException ?? ConvertException(ex);
            var safeMessage = SensitiveDataSanitizer.Sanitize(connectionException.Message);
            RecordConnectionLog($"Connect failed: {connectionException.Code} stage={stage} error={ex.GetType().Name}: {safeMessage}");
            if (_logger is not null)
            {
                LogConnectFailed(
                    _logger,
                    connectionException.Code,
                    ex.GetType().Name,
                    stage,
                    connectWatch.ElapsedMilliseconds,
                    SingBoxProcess.CleanDiagnosticText(safeMessage, 300));
            }

            await StopTrafficSamplerAsync().ConfigureAwait(false);
            await RollbackQuietlyAsync(stage).ConfigureAwait(false);
            if (!Superseded())
            {
                SetState(TunnelState.Failed, mode, connectionException.Code, safeMessage);
            }

            throw connectionException;
        }
    }

    private async Task<ProxyHttpCheckResult> ProbeVerificationTargetsAsync(
        Uri proxyUri,
        TimeSpan timeoutPerTarget,
        CancellationToken cancellationToken)
    {
        int? latencyMs = null;
        foreach (var target in _verificationUrls)
        {
            var probe = await _verificationProxy.CheckHttp204Async(
                target,
                proxyUri,
                timeoutPerTarget,
                cancellationToken).ConfigureAwait(false);
            if (!probe.IsHttp204)
            {
                return WithVerificationTarget(probe, target);
            }

            if (probe.LatencyMs is int value)
            {
                latencyMs = latencyMs is null ? value : Math.Max(latencyMs.Value, value);
            }
        }

        return new ProxyHttpCheckResult
        {
            IsHttp204 = true,
            LatencyMs = latencyMs,
            HttpStatus = 204,
            FailureKind = CheckFailureKind.None,
        };
    }

    private async Task<ProxyHttpCheckResult> WaitForVerificationAsync(Uri? proxyUri, bool directThroughTunnel, CancellationToken cancellationToken)
    {
        var targets = _verificationUrls;
        var useProxy = !directThroughTunnel;
        var passed = new bool[targets.Count];
        var latencies = new int?[targets.Count];
        var lastFailures = new ProxyHttpCheckResult?[targets.Count];
        var attempts = 0;
        var stopwatch = Stopwatch.StartNew();
        var deadline = DateTimeOffset.UtcNow + _verificationTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_core.IsRunning)
            {
                var exited = new ProxyHttpCheckResult
                {
                    FailureKind = CheckFailureKind.ProxyUnavailable,
                    ErrorSanitized = "sing-box exited before the tunnel was verified.",
                };
                if (_logger is not null)
                {
                    LogVerificationFailed(
                        _logger,
                        useProxy,
                        attempts,
                        exited.FailureKind,
                        Array.Find(lastFailures, static failure => failure is not null)?.HttpStatus,
                        stopwatch.ElapsedMilliseconds,
                        exited.ErrorSanitized);
                }

                RecordConnectionLog($"Verification failed (proxy={useProxy}, attempts={attempts}, kind={exited.FailureKind}): {exited.ErrorSanitized}");
                return exited;
            }

            var deadlineReached = false;
            for (var index = 0; index < targets.Count; index++)
            {
                if (passed[index])
                {
                    continue;
                }

                var remaining = deadline - DateTimeOffset.UtcNow;
                var attemptTimeout = remaining < TimeSpan.FromSeconds(3) ? remaining : TimeSpan.FromSeconds(3);
                if (attemptTimeout <= TimeSpan.Zero)
                {
                    deadlineReached = true;
                    break;
                }

                attempts++;
                var probe = directThroughTunnel
                    ? await _verificationProxy.CheckDirectHttp204Async(targets[index], attemptTimeout, cancellationToken).ConfigureAwait(false)
                    : await _verificationProxy.CheckHttp204Async(targets[index], proxyUri, attemptTimeout, cancellationToken).ConfigureAwait(false);
                if (probe.IsHttp204)
                {
                    passed[index] = true;
                    latencies[index] = probe.LatencyMs;
                    lastFailures[index] = null;
                }
                else
                {
                    lastFailures[index] = probe;
                }
            }

            if (passed.All(static value => value))
            {
                int? latencyMs = null;
                foreach (var value in latencies)
                {
                    if (value is int latency)
                    {
                        latencyMs = latencyMs is null ? latency : Math.Max(latencyMs.Value, latency);
                    }
                }

                var verified = new ProxyHttpCheckResult
                {
                    IsHttp204 = true,
                    LatencyMs = latencyMs,
                    HttpStatus = 204,
                    FailureKind = CheckFailureKind.None,
                };
                if (_logger is not null)
                {
                    LogVerificationSucceeded(_logger, useProxy, attempts, verified.LatencyMs, stopwatch.ElapsedMilliseconds);
                }

                return verified;
            }

            if (deadlineReached)
            {
                break;
            }

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        var failedIndex = Array.FindIndex(passed, static value => !value);
        var result = new ProxyHttpCheckResult
        {
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "Verification timed out.",
        };
        if (failedIndex >= 0 && lastFailures[failedIndex] is { } failure)
        {
            result = failure;
        }

        if (failedIndex >= 0)
        {
            result = WithVerificationTarget(result, targets[failedIndex]);
        }

        if (_logger is not null)
        {
            LogVerificationFailed(
                _logger,
                useProxy,
                attempts,
                result.FailureKind,
                result.HttpStatus,
                stopwatch.ElapsedMilliseconds,
                SingBoxProcess.CleanDiagnosticText(result.ErrorSanitized, 300));
        }

        RecordConnectionLog($"Verification failed (proxy={useProxy}, attempts={attempts}, kind={result.FailureKind}, status={result.HttpStatus}): {result.ErrorSanitized}");
        return result;
    }

    private static ProxyHttpCheckResult WithVerificationTarget(ProxyHttpCheckResult result, Uri target)
    {
        if (string.IsNullOrWhiteSpace(result.ErrorSanitized) || string.IsNullOrEmpty(target.Host))
        {
            return result;
        }

        return result with { ErrorSanitized = target.Host + ": " + result.ErrorSanitized };
    }

    private async Task<SplitTunnelingOptions> LoadSplitTunnelingAsync(CancellationToken cancellationToken)
    {
        await _splitTunnelRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var profile = await _splitTunnelRepository.GetActiveProfileAsync(cancellationToken).ConfigureAwait(false);
        var enabled = await _splitTunnelRepository.GetSplitTunnelingEnabledAsync(cancellationToken).ConfigureAwait(false);
        var serviceRouting = await _splitTunnelRepository.GetServiceRoutingAsync(cancellationToken).ConfigureAwait(false);
        return _renderOptions.SplitTunneling with
        {
            Enabled = enabled,
            Profile = profile,
            RuleSetDirectory = _renderOptions.SplitTunneling.RuleSetDirectory,
            PreferExternalRuleSets = _renderOptions.SplitTunneling.PreferExternalRuleSets,
            ServiceRouting = serviceRouting,
        };
    }

    private async Task WaitForCoreReadyAsync(CancellationToken cancellationToken)
    {
        if (!_core.IsRunning)
        {
            throw CheckFailure(nameof(TunnelFailureKind.CoreStartFailed), "sing-box exited during startup.");
        }

        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async Task WaitForTunRouteAsync(string adapterName, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryGetInterfaceIndex(adapterName, out var tunIndex)
                && TryGetBestInterfaceIndex(IPAddress.Parse("1.1.1.1"), out var bestIndex)
                && bestIndex == tunIndex)
            {
                return;
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        throw CheckFailure(nameof(TunnelFailureKind.RouteOrDnsFailed), "TUN route did not become active.");
    }

    private static bool TryGetInterfaceIndex(string adapterName, out uint index)
    {
        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up
                || !string.Equals(networkInterface.Name, adapterName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var ipv4 = networkInterface.GetIPProperties().GetIPv4Properties();
            if (ipv4 is not null)
            {
                index = (uint)ipv4.Index;
                return true;
            }
        }

        index = 0;
        return false;
    }

    private static bool TryGetBestInterfaceIndex(IPAddress destination, out uint index)
    {
        index = 0;
        var addressBytes = destination.GetAddressBytes();
        if (addressBytes.Length != 4)
        {
            return false;
        }

        var address = new SockaddrIn
        {
            Family = 2, // AF_INET
            Port = 0,
            Address = BitConverter.ToUInt32(addressBytes, 0),
            Zero = 0,
        };
        return GetBestInterfaceEx(ref address, out index) == 0;
    }

    private static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SockaddrIn
    {
        public ushort Family;
        public ushort Port;
        public uint Address;
        public ulong Zero;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetBestInterfaceEx(ref SockaddrIn destination, out uint bestInterfaceIndex);

    private async Task RollbackQuietlyAsync(string stage)
    {
        try
        {
            await DisconnectCoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Best-effort rollback; original connection error wins.
            RecordConnectionLog($"Rollback failed at stage {stage}: {ex.GetType().Name}: {ex.Message}");
            if (_logger is not null)
            {
                LogRollbackFailed(
                    _logger,
                    stage,
                    ex.GetType().Name,
                    SingBoxProcess.CleanDiagnosticText(ex.Message, 300));
            }
        }
    }

    private void RecordConnectionLog(string message)
    {
        var cleaned = SingBoxProcess.CleanDiagnosticText(message, 400);
        if (cleaned.Length == 0)
        {
            return;
        }

        _recentConnectionLogs.Enqueue($"{DateTimeOffset.Now:HH:mm:ss} [connection] {cleaned}");
        while (_recentConnectionLogs.Count > 200)
        {
            _recentConnectionLogs.TryDequeue(out _);
        }
    }

    private static string ShortId(string id) => id.Length <= 8 ? id : id[..8];

    private async Task DisconnectCoreAsync()
    {
        Exception? firstError = null;
        try
        {
            await StopTrafficSamplerAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            firstError = ex;
        }

        var coreStopped = false;
        try
        {
            await _core.StopAsync().ConfigureAwait(false);
            coreStopped = true;
        }
        catch (Exception ex)
        {
            firstError ??= ex;
        }

        if (_proxyApplication is not null && OperatingSystem.IsWindows())
        {
            try
            {
                WindowsSystemProxyManager.RestoreConditional(_proxyApplication);
                _proxyApplication = null;
            }
            catch (Exception ex)
            {
                firstError ??= ex;
            }
        }

        if (coreStopped && _proxyApplication is null)
        {
            try
            {
                await _recovery.ClearAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                firstError ??= ex;
            }
        }

        if (!_core.IsRunning)
        {
            try
            {
                _core.CleanupStaleRuntimeFiles();
            }
            catch (Exception ex)
            {
                firstError ??= ex;
            }
        }

        lock (_trafficSync)
        {
            _currentServer = null;
            _currentSplitTunneling = new SplitTunnelingOptions();
            _connectionId = null;
            _connectedAt = null;
            _sessionDownloadBytes = 0;
            _sessionUploadBytes = 0;
            _downloadKbps = 0;
            _uploadKbps = 0;
        }

        _runtimeProbeProxy = null;
        _healthTracker.Reset();
        _lastHealthProbeHealthy = null;
        _lastHealthCheckAt = null;

        if (_killSwitchEnabled)
        {
            try
            {
                await ApplyKillSwitchAsync(server: null, cancellationToken: CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                firstError ??= ex;
            }
        }

        if (firstError is not null)
        {
            ExceptionDispatchInfo.Capture(firstError).Throw();
        }
    }

    private void StartTrafficSampler(Uri connectionsUri, string secret, string connectionId)
    {
        lock (_trafficSync)
        {
            if (!string.Equals(_connectionId, connectionId, StringComparison.Ordinal))
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _trafficCts = cts;
            _trafficTask = Task.Run(() => TrafficSamplingLoopAsync(connectionsUri, secret, connectionId, cts.Token));
        }
    }

    private async Task StopTrafficSamplerAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_trafficSync)
        {
            cts = _trafficCts;
            task = _trafficTask;
            _trafficCts = null;
            _trafficTask = null;
        }

        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        var completed = true;
        if (task is not null)
        {
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                completed = false;
            }
            catch
            {
                // Canceled or transient sampling failure; sampling state is already detached.
            }
        }

        if (completed)
        {
            cts.Dispose();
        }
    }

    private async Task TrafficSamplingLoopAsync(Uri connectionsUri, string secret, string connectionId, CancellationToken cancellationToken)
    {
        long lastDownload = 0;
        long lastUpload = 0;
        var hasBaseline = false;
        var lastTimestamp = Stopwatch.GetTimestamp();

        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var totals = await TryFetchTrafficTotalsAsync(connectionsUri, secret, cancellationToken).ConfigureAwait(false);
                if (totals is null)
                {
                    continue;
                }

                var now = Stopwatch.GetTimestamp();
                var elapsedSeconds = Math.Max(0.05, (now - lastTimestamp) / (double)Stopwatch.Frequency);
                lastTimestamp = now;

                ConnectionStatus? snapshot = null;
                var active = true;
                lock (_trafficSync)
                {
                    if (!string.Equals(_connectionId, connectionId, StringComparison.Ordinal)
                        || _status.State != TunnelState.Connected)
                    {
                        active = false;
                    }
                    else
                    {
                        var download = totals.Value.Download;
                        var upload = totals.Value.Upload;
                        if (!hasBaseline)
                        {
                            hasBaseline = true;
                            lastDownload = download;
                            lastUpload = upload;
                            _downloadKbps = 0;
                            _uploadKbps = 0;
                        }
                        else
                        {
                            var downloadDelta = download >= lastDownload ? download - lastDownload : download;
                            var uploadDelta = upload >= lastUpload ? upload - lastUpload : upload;
                            lastDownload = download;
                            lastUpload = upload;
                            _downloadKbps = downloadDelta * 8.0 / elapsedSeconds / 1000.0;
                            _uploadKbps = uploadDelta * 8.0 / elapsedSeconds / 1000.0;
                        }

                        // Clash API totals are cumulative for the core process since it started,
                        // which matches the tunnel session lifetime because each session starts a fresh core.
                        _sessionDownloadBytes = download;
                        _sessionUploadBytes = upload;
                        snapshot = BuildStatusLocked();
                    }
                }

                if (!active)
                {
                    break;
                }

                if (snapshot is not null)
                {
                    Publish(IpcEvents.Traffic, snapshot);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Sampler stopped by disconnect/connect/shutdown.
        }
        catch
        {
            // Traffic telemetry must never affect the tunnel lifecycle.
        }
    }

    private static async Task<(long Download, long Upload)?> TryFetchTrafficTotalsAsync(
        Uri connectionsUri,
        string secret,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, connectionsUri);
            if (!string.IsNullOrEmpty(secret))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response = await TrafficHttpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return ClashApiTrafficParser.TryParse(json, out var download, out var upload)
                ? (download, upload)
                : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static bool ShouldFailOver(Exception exception)
    {
        if (exception is OperationCanceledException)
        {
            return false;
        }

        if (exception is not VpnConnectionException vpnConnectionException)
        {
            return true;
        }

        return vpnConnectionException.Code is not (
            nameof(TunnelFailureKind.AdminRequired)
            or nameof(TunnelFailureKind.CoreMissing)
            or nameof(TunnelFailureKind.WintunMissing)
            or nameof(TunnelFailureKind.Unauthorized)
            or nameof(TunnelFailureKind.Canceled)
            or nameof(TunnelFailureKind.Disconnected));
    }

    private static VpnConnectionException CheckFailure(string code, string message) => new(code, SensitiveDataSanitizer.Sanitize(message));

    private static VpnConnectionException ConvertException(Exception exception)
    {
        static string DetailOr(string? detail, string fallback)
        {
            var cleaned = SingBoxProcess.CleanDiagnosticText(detail, 300);
            return cleaned.Length == 0 ? fallback : cleaned;
        }

        return exception switch
        {
            FileNotFoundException => CheckFailure(nameof(TunnelFailureKind.CoreMissing), "sing-box or Wintun was not found."),
            UnauthorizedAccessException => CheckFailure(nameof(TunnelFailureKind.AdminRequired), "Required permissions or file access are missing."),
            TimeoutException => CheckFailure(nameof(TunnelFailureKind.CoreStartFailed), "Operation timed out."),
            FormatException => CheckFailure(nameof(TunnelFailureKind.InvalidConfig), "Invalid server configuration."),
            JsonException => CheckFailure(nameof(TunnelFailureKind.InvalidConfig), "Invalid server configuration."),
            ArgumentOutOfRangeException => CheckFailure(nameof(TunnelFailureKind.InvalidConfig), "Invalid server configuration."),
            ArgumentException argumentException => CheckFailure(
                nameof(TunnelFailureKind.InvalidConfig),
                DetailOr(argumentException.Message, "Invalid server configuration.")),
            NotSupportedException notSupportedException => CheckFailure(
                nameof(TunnelFailureKind.Unsupported),
                DetailOr(notSupportedException.Message, "Server transport or protocol is not supported.")),
            InvalidOperationException invalidOperationException => CheckFailure(
                nameof(TunnelFailureKind.CoreStartFailed),
                DetailOr(invalidOperationException.Message, "sing-box failed to start or rejected generated configuration.")),
            Win32Exception => CheckFailure(nameof(TunnelFailureKind.CoreStartFailed), "sing-box could not be started."),
            IOException => CheckFailure(nameof(TunnelFailureKind.CoreStartFailed), "sing-box runtime files could not be accessed."),
            _ => CheckFailure(nameof(TunnelFailureKind.Internal), "VPN connection failed. Check sanitized logs."),
        };
    }

    private void SetState(TunnelState state, VpnConnectionMode mode, string? errorCode, string? errorMessage)
    {
        var currentServer = _currentServer;
        SetState(state, mode, currentServer, errorCode, errorMessage);
    }

    private void SetState(TunnelState state, VpnConnectionMode mode, ServerConfig? server, string? errorCode, string? errorMessage)
    {
        ConnectionStatus snapshot;
        lock (_trafficSync)
        {
            _status = _status with
            {
                State = state,
                Mode = mode,
                ServerId = server?.Id ?? _status.ServerId,
                ServerName = server?.DisplayName ?? _status.ServerName,
                Country = server?.Country ?? _status.Country,
                PingMs = state == TunnelState.Connected ? _status.PingMs : null,
                ErrorCode = errorCode,
                ErrorMessage = errorMessage,
                KillSwitch = _killSwitchEnabled,
                ConnectedAt = state == TunnelState.Connected ? _connectedAt : null,
                DownloadKbps = _downloadKbps,
                UploadKbps = _uploadKbps,
                SessionDownloadBytes = _sessionDownloadBytes,
                SessionUploadBytes = _sessionUploadBytes,
            };
            snapshot = BuildStatusLocked();
        }

        Publish(IpcEvents.StatusChanged, snapshot);
    }

    private ConnectionStatus BuildStatusSnapshot()
    {
        lock (_trafficSync)
        {
            return BuildStatusLocked();
        }
    }

    private ConnectionStatus BuildStatusLocked()
    {
        return _status with
        {
            DownloadKbps = _status.State == TunnelState.Connected ? _downloadKbps : 0,
            UploadKbps = _status.State == TunnelState.Connected ? _uploadKbps : 0,
            SessionDownloadBytes = _sessionDownloadBytes,
            SessionUploadBytes = _sessionUploadBytes,
        };
    }

    private async Task<SplitTunnelProfile> GetSplitTunnelProfileAsync(string? profileId, CancellationToken cancellationToken)
    {
        await _splitTunnelRepository.InitializeAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return await _splitTunnelRepository.GetActiveProfileAsync(cancellationToken).ConfigureAwait(false);
        }

        return await _splitTunnelRepository.GetProfileAsync(profileId, cancellationToken).ConfigureAwait(false)
            ?? throw new VpnConnectionException(nameof(TunnelFailureKind.InvalidRequest), "Split-tunneling profile not found.");
    }

    private async Task<SplitTunnelUpdateResult> ReloadSplitTunnelAsync(CancellationToken cancellationToken)
    {
        if (!_core.IsRunning || _currentServer is null)
        {
            Publish(IpcEvents.RulesUpdated, _status);
            return new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.NotConnected };
        }

        return await UpdateSplitTunnelingAsync(restartIfRequired: true, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static string? ReadOptionalSearch(JsonElement payload)
    {
        if (payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return null;
        }

        if (payload.ValueKind == JsonValueKind.String)
        {
            return payload.GetString();
        }

        if (payload.ValueKind == JsonValueKind.Object)
        {
            return ReadPayload<ApplicationSearchRequest>(payload).Search;
        }

        throw new FormatException("Invalid application search payload.");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_core.IsRunning || _proxyApplication is not null || _status.State != TunnelState.Disconnected)
            {
                await DisconnectAsync().ConfigureAwait(false);
            }
            else
            {
                await _recovery.ClearAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // RecoveryManager.RecoverAsync will retry conditional restore on next service start.
        }
        finally
        {
            await StopTrafficSamplerAsync().ConfigureAwait(false);
            _operationLock.Dispose();
            _serviceRoutingCommandHandler.Dispose();
        }
    }

    private void Publish(string type, object payload)
    {
        var ipcEvent = new IpcEvent { Type = type, Payload = ToJson(payload) };
        EventRaised?.Invoke(ipcEvent);
    }

    private void PublishError(string errorType, string? message = null)
    {
        var cleaned = message is null ? null : SingBoxProcess.CleanDiagnosticText(message, 300);
        if (cleaned is { Length: > 0 })
        {
            RecordConnectionLog($"Service error: {errorType}: {cleaned}");
        }

        Publish(IpcEvents.Error, new
        {
            ErrorType = errorType,
            Message = cleaned,
        });
    }

    public void NotifySourcesUpdated()
    {
        Publish(IpcEvents.SourceUpdated, BuildStatusSnapshot());
        NotifyServersUpdated();
    }

    public void NotifyServersUpdated()
    {
        Publish(IpcEvents.ServersUpdated, BuildStatusSnapshot());
    }

    /// <summary>Publishes one finished background auto-check batch for live list updates in the UI.</summary>
    public void PublishAutoCheckedServers(IReadOnlyList<CheckResult> results)
    {
        if (results.Count == 0)
        {
            return;
        }

        Publish(IpcEvents.ServersChecked, results);
    }

    /// <summary>
    /// Handles servers deleted by the background auto-checker: disconnects the tunnel first if the
    /// active server was removed, then publishes the removed identifiers so UI rows disappear live.
    /// </summary>
    public async Task HandleAutoRemovedServersAsync(
        IReadOnlyList<string> serverIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serverIds);
        if (serverIds.Count == 0)
        {
            return;
        }

        var activeServerId = _status.ServerId ?? _currentServer?.Id;
        if (!string.IsNullOrWhiteSpace(activeServerId)
            && serverIds.Contains(activeServerId, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                await DisconnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (_logger is not null)
                {
                    LogRemovedServerDisconnectFailed(_logger, ex.GetType().Name);
                }
            }
        }

        if (_logger is not null)
        {
            LogServersAutoRemoved(_logger, serverIds.Count);
        }

        Publish(IpcEvents.ServersRemoved, serverIds);
    }

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information, Message = "Connect started: Server={ServerId} Protocol={Protocol} Mode={Mode}")]
    private static partial void LogConnectStarted(ILogger logger, string serverId, ServerProtocol protocol, VpnConnectionMode mode);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Information, Message = "Connect completed: Server={ServerId} Mode={Mode} ElapsedMs={ElapsedMs} LatencyMs={LatencyMs}")]
    private static partial void LogConnectCompleted(ILogger logger, string serverId, VpnConnectionMode mode, long elapsedMs, int? latencyMs);

    [LoggerMessage(EventId = 4003, Level = LogLevel.Information, Message = "Connect canceled at stage {Stage}.")]
    private static partial void LogConnectCanceled(ILogger logger, string stage);

    [LoggerMessage(EventId = 4004, Level = LogLevel.Warning, Message = "Connect failed: Code={Code} ErrorType={ErrorType} Stage={Stage} ElapsedMs={ElapsedMs} Detail={Detail}")]
    private static partial void LogConnectFailed(ILogger logger, string code, string errorType, string stage, long elapsedMs, string detail);

    [LoggerMessage(EventId = 4005, Level = LogLevel.Warning, Message = "Connect rollback failed at stage {Stage}: ErrorType={ErrorType} Detail={Detail}")]
    private static partial void LogRollbackFailed(ILogger logger, string stage, string errorType, string detail);

    [LoggerMessage(EventId = 4006, Level = LogLevel.Information, Message = "Verification succeeded: Proxy={UseProxy} Attempts={Attempts} LatencyMs={LatencyMs} ElapsedMs={ElapsedMs}")]
    private static partial void LogVerificationSucceeded(ILogger logger, bool useProxy, int attempts, int? latencyMs, long elapsedMs);

    [LoggerMessage(EventId = 4007, Level = LogLevel.Warning, Message = "Verification failed: Proxy={UseProxy} Attempts={Attempts} FailureKind={FailureKind} HttpStatus={HttpStatus} ElapsedMs={ElapsedMs} Error={Error}")]
    private static partial void LogVerificationFailed(ILogger logger, bool useProxy, int attempts, CheckFailureKind failureKind, int? httpStatus, long elapsedMs, string? error);

    [LoggerMessage(EventId = 4008, Level = LogLevel.Information, Message = "Auto-check removed {Count} failed server(s).")]
    private static partial void LogServersAutoRemoved(ILogger logger, int count);

    [LoggerMessage(EventId = 4009, Level = LogLevel.Warning, Message = "Disconnect after auto-removing the active server failed: ErrorType={ErrorType}")]
    private static partial void LogRemovedServerDisconnectFailed(ILogger logger, string errorType);

    private static ServerSummary ToServerSummary(ServerConfig server, CheckResult? latestCheck)
    {
        // Only a verified real connection may surface ping/speed/jitter; failed checks keep
        // their diagnostic TCP/proxy latency in history but never become a user-visible ping.
        var verified = latestCheck is { Success: true } ? latestCheck : null;
        return new ServerSummary
        {
            Id = server.Id,
            Protocol = server.Protocol.ToString(),
            Host = server.Host,
            Port = server.Port,
            DisplayName = server.DisplayName,
            Country = server.Country,
            Source = server.Source,
            IsFavorite = server.IsFavorite,
            IsEnabled = server.IsEnabled,
            LatencyMs = verified?.LatencyMs,
            DownloadKbps = verified?.DownloadKbps,
            UploadKbps = verified?.UploadKbps,
            JitterMs = verified?.JitterMs,
            LastCheckedAt = server.LastCheckedAt ?? latestCheck?.CheckedAt,
            LastSuccessAt = server.LastSuccessAt,
            LastError = server.LastError,
        };
    }

    private static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static T ReadPayload<T>(JsonElement payload)
    {
        if (payload.ValueKind == JsonValueKind.Undefined || payload.ValueKind == JsonValueKind.Null)
        {
            throw new FormatException("Command payload is required.");
        }

        return payload.Deserialize<T>(JsonOptions) ?? throw new FormatException("Command payload is invalid.");
    }

    private static JsonElement ToJson(object? value)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
