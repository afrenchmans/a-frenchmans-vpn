using VpnClient.Core.Models;
using VpnClient.Core.Security;

namespace VpnClient.Core.Checking;

public sealed class ServerChecker : IServerChecker
{
    private readonly ITcpHandshakeChecker _tcpChecker;
    private readonly IProxyHttpChecker _proxyChecker;
    private readonly ServerCheckOptions _options;

    public ServerChecker(
        ITcpHandshakeChecker tcpChecker,
        IProxyHttpChecker proxyChecker,
        ServerCheckOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tcpChecker);
        ArgumentNullException.ThrowIfNull(proxyChecker);
        _tcpChecker = tcpChecker;
        _proxyChecker = proxyChecker;
        _options = options ?? new ServerCheckOptions();
        _options.Validate();
    }

    public async Task<CheckResult> CheckAsync(ServerConfig server, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);

        if (string.IsNullOrWhiteSpace(server.Id)
            || !ServerIdentity.IsValidHost(server.Host)
            || !ServerIdentity.IsValidPort(server.Port))
        {
            return CheckResult.Failed(server.Id ?? string.Empty, CheckFailureKind.Unsupported, "Invalid server identity, host, or port.");
        }

        using var overallTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        overallTimeout.CancelAfter(_options.OverallTimeout);
        var checkedAt = DateTimeOffset.UtcNow;

        try
        {
            var tcpChecked = ServerTransport.UsesTcpHandshake(server.Protocol);
            var tcp = tcpChecked
                ? await _tcpChecker.CheckAsync(server.Host, server.Port, _options.ConnectTimeout, overallTimeout.Token).ConfigureAwait(false)
                : new TcpCheckResult { Connected = false };
            var proxyUri = _options.ProxyResolver?.Invoke(server) ?? _options.ProxyUri;
            var targets = _options.VerificationUrls;
            var probesByTarget = new List<ProxyHttpCheckResult>[targets.Count];
            for (var index = 0; index < targets.Count; index++)
            {
                probesByTarget[index] = [];
            }

            var verificationStopped = false;
            for (var round = 0; round < _options.StabilityProbes && !verificationStopped; round++)
            {
                for (var index = 0; index < targets.Count; index++)
                {
                    var probes = probesByTarget[index];
                    if (!ServerProbeQuality.CanStillPass(
                        _options.StabilityProbes,
                        probes.Count,
                        probes.Count(static probe => probe.IsHttp204)))
                    {
                        verificationStopped = true;
                        break;
                    }

                    var probe = await _proxyChecker.CheckHttp204Async(
                        targets[index],
                        proxyUri,
                        _options.RequestTimeout,
                        overallTimeout.Token).ConfigureAwait(false);
                    probes.Add(probe);
                    if (!ServerProbeQuality.CanStillPass(
                        _options.StabilityProbes,
                        probes.Count,
                        probes.Count(static probe => probe.IsHttp204)))
                    {
                        verificationStopped = true;
                        break;
                    }
                }
            }

            var targetProbes = new List<ServerProbeTarget>(targets.Count);
            for (var index = 0; index < targets.Count; index++)
            {
                targetProbes.Add(new ServerProbeTarget(targets[index], probesByTarget[index]));
            }

            var firstProxy = probesByTarget[0].Count > 0
                ? probesByTarget[0][0]
                : new ProxyHttpCheckResult { FailureKind = CheckFailureKind.Timeout, ErrorSanitized = "Server verification produced no probe results." };
            var quality = ServerProbeQuality.SummarizeTargets(targetProbes);
            var tcpConnected = tcp.Connected;
            var proxyConnected = quality.Passed;
            // The proxied HTTP 204 probe is the authoritative data-path check. A direct TCP
            // handshake is only diagnostic: WireGuard uses UDP, and local TCP filtering can
            // differ from the core's own connection without meaning the server is unusable.
            var verificationSucceeded = proxyConnected;
            double? downloadKbps = null;
            double? uploadKbps = null;
            DateTimeOffset? speedMeasuredAt = null;

            if (proxyConnected && _options.CheckSpeed && _options.DownloadSpeedUrl is not null && !overallTimeout.IsCancellationRequested)
            {
                downloadKbps = await TryCheckDownloadSpeedAsync(proxyUri, overallTimeout.Token, cancellationToken).ConfigureAwait(false);
                if (downloadKbps is > 0)
                {
                    speedMeasuredAt = DateTimeOffset.UtcNow;
                }
            }

            if (proxyConnected && _options.CheckUpload && _options.UploadSpeedUrl is not null && !overallTimeout.IsCancellationRequested)
            {
                uploadKbps = await TryCheckUploadSpeedAsync(proxyUri, overallTimeout.Token, cancellationToken).ConfigureAwait(false);
                if (uploadKbps is > 0)
                {
                    speedMeasuredAt = DateTimeOffset.UtcNow;
                }
            }

            var proxyLatencyMs = quality.MedianLatencyMs ?? firstProxy.LatencyMs;
            var latencyMs = proxyLatencyMs ?? tcp.LatencyMs;
            var failureKind = verificationSucceeded
                ? CheckFailureKind.None
                : DetermineFailure(tcp, quality, tcpConnected, proxyConnected, tcpChecked);
            return new CheckResult
            {
                ServerId = server.Id,
                CheckedAt = checkedAt,
                TcpConnected = tcpConnected,
                ProxyHttp204Connected = proxyConnected,
                Success = verificationSucceeded,
                TcpLatencyMs = tcp.LatencyMs,
                ProxyLatencyMs = proxyLatencyMs,
                LatencyMs = latencyMs,
                ConnectMs = firstProxy.ConnectMs ?? tcp.LatencyMs,
                FirstByteMs = firstProxy.FirstByteMs,
                DownloadKbps = downloadKbps,
                UploadKbps = uploadKbps,
                SpeedMeasuredAt = speedMeasuredAt,
                JitterMs = quality.JitterMs,
                ProbeCount = quality.ProbeCount,
                ProbeSuccessCount = quality.ProbeSuccessCount,
                HttpStatus = quality.HttpStatus ?? firstProxy.HttpStatus,
                FailureKind = failureKind,
                ErrorSanitized = verificationSucceeded ? null : BuildError(tcp, quality, firstProxy),
            }.WithoutMetricsOnFailure();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return CheckResult.Failed(server.Id, CheckFailureKind.Timeout, "Server check timed out.", tcpConnected: false);
        }
        catch (HttpRequestException)
        {
            return CheckResult.Failed(server.Id, CheckFailureKind.RequestFailed, "HTTP check failed.");
        }
        catch (UriFormatException)
        {
            return CheckResult.Failed(server.Id, CheckFailureKind.Unsupported, "Invalid check or proxy URL.");
        }
        catch (FormatException)
        {
            return CheckResult.Failed(server.Id, CheckFailureKind.Unsupported, "Invalid check or proxy URL.");
        }
    }

    public async Task<IReadOnlyList<CheckResult>> CheckManyAsync(IEnumerable<ServerConfig> servers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(servers);
        var serverList = servers
            .Where(static server => server.IsEnabled)
            .DistinctBy(static server => server.Id)
            .ToList();
        if (serverList.Count == 0)
        {
            return [];
        }

        using var gate = new SemaphoreSlim(_options.MaxConcurrency, _options.MaxConcurrency);
        var tasks = serverList.Select(async server =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await CheckAsync(server, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var safeType = ex.GetType().Name;
                return CheckResult.Failed(server.Id, CheckFailureKind.RequestFailed, "Unexpected check failure: " + safeType, tcpConnected: false);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    private async Task<double?> TryCheckDownloadSpeedAsync(
        Uri? proxyUri,
        CancellationToken operationToken,
        CancellationToken userToken)
    {
        if (_options.DownloadSpeedUrl is null)
        {
            return null;
        }

        try
        {
            var download = await _proxyChecker.CheckDownloadSpeedAsync(
                _options.DownloadSpeedUrl,
                proxyUri,
                _options.SpeedSampleBytes,
                _options.SpeedTimeout,
                operationToken).ConfigureAwait(false);
            return download.Success ? download.SpeedKbps : null;
        }
        catch (OperationCanceledException) when (userToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The optional speed measurement must not invalidate an already verified server.
            return null;
        }
    }

    private async Task<double?> TryCheckUploadSpeedAsync(
        Uri? proxyUri,
        CancellationToken operationToken,
        CancellationToken userToken)
    {
        if (_options.UploadSpeedUrl is null)
        {
            return null;
        }

        try
        {
            var upload = await _proxyChecker.CheckUploadSpeedAsync(
                _options.UploadSpeedUrl,
                proxyUri,
                _options.SpeedSampleBytes,
                _options.SpeedTimeout,
                operationToken).ConfigureAwait(false);
            return upload.Success ? upload.SpeedKbps : null;
        }
        catch (OperationCanceledException) when (userToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The optional speed measurement must not invalidate an already verified server.
            return null;
        }
    }

    private static CheckFailureKind DetermineFailure(
        TcpCheckResult tcp,
        ServerProbeQualitySummary quality,
        bool tcpConnected,
        bool proxyConnected,
        bool tcpChecked)
    {
        if (tcpChecked && !tcpConnected)
        {
            return tcp.FailureKind == CheckFailureKind.None ? CheckFailureKind.TcpConnect : tcp.FailureKind;
        }

        if (!proxyConnected)
        {
            return quality.FailureKind == CheckFailureKind.None ? CheckFailureKind.UnexpectedStatus : quality.FailureKind;
        }

        return CheckFailureKind.RequestFailed;
    }

    private static string BuildError(TcpCheckResult tcp, ServerProbeQualitySummary quality, ProxyHttpCheckResult firstProxy)
    {
        var pieces = new[] { tcp.ErrorSanitized, quality.ErrorSanitized ?? firstProxy.ErrorSanitized }
            .Where(static message => !string.IsNullOrWhiteSpace(message));
        var message = string.Join(" ", pieces);
        return message.Length == 0 ? "Server check failed." : SensitiveDataSanitizer.Sanitize(message);
    }
}
