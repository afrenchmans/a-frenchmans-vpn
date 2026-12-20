using System.Net;
using System.Net.Sockets;
using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.Core.Persistence;
using VpnClient.Core.SingBox;
using VpnClient.Service.CoreProcess;

namespace VpnClient.Service.Checking;

public sealed class SingBoxServerChecker(
    SingBoxOptions coreOptions,
    ServerCheckOptions checkOptions,
    ITcpHandshakeChecker tcpChecker,
    IProxyHttpChecker proxyChecker,
    IServerCheckRepository? checkRepository = null) : IServerChecker
{
    private const int SpeedHistoryLookback = 200;

    public async Task<CheckResult> CheckAsync(ServerConfig server, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        var checkedAt = DateTimeOffset.UtcNow;
        IReadOnlyList<CheckResult>? recentHistory = null;
        if (checkOptions.CheckSpeed || checkOptions.CheckUpload)
        {
            recentHistory = await TryGetRecentHistoryAsync(server.Id, cancellationToken).ConfigureAwait(false);
        }

        var tcpChecked = ServerTransport.UsesTcpHandshake(server.Protocol);
        var tcp = tcpChecked
            ? await tcpChecker.CheckAsync(server.Host, server.Port, checkOptions.ConnectTimeout, cancellationToken).ConfigureAwait(false)
            : new TcpCheckResult { Connected = false };
        var tcpConnected = tcp.Connected;

        var localPort = GetFreeLoopbackPort();
        var localProxy = new Uri($"http://127.0.0.1:{localPort}");
        var temporaryRuntime = Path.Combine(coreOptions.RuntimeDirectory, "probes", Guid.NewGuid().ToString("N"));
        var rendered = SingBoxConfigRenderer.RenderProbe(server, localPort);

        ProxyHttpCheckResult? proxy = null;
        ServerProbeQualitySummary? quality = null;
        var failureKind = CheckFailureKind.None;
        string? error = tcpChecked ? tcp.ErrorSanitized : null;
        double? downloadKbps = null;
        double? uploadKbps = null;

        try
        {
            var processOptions = coreOptions with
            {
                WorkingDirectory = Path.Combine(temporaryRuntime, "work"),
                RuntimeDirectory = temporaryRuntime,
                RequireWintun = false,
                CheckTimeout = checkOptions.ConnectTimeout + TimeSpan.FromSeconds(5),
                StopTimeout = TimeSpan.FromSeconds(3),
            };
            Directory.CreateDirectory(processOptions.WorkingDirectory);
            await using var core = new SingBoxProcess(processOptions);
            await core.StartAsync(rendered, requireWintun: false, cancellationToken: cancellationToken).ConfigureAwait(false);

            proxy = await WaitForProxyVerificationAsync(localProxy, checkOptions.RequestTimeout, cancellationToken).ConfigureAwait(false);
            var probes = new List<ProxyHttpCheckResult> { proxy };
            for (var index = 1; index < checkOptions.StabilityProbes; index++)
            {
                if (!ServerProbeQuality.CanStillPass(
                    checkOptions.StabilityProbes,
                    probes.Count,
                    probes.Count(static probe => probe.IsHttp204)))
                {
                    break;
                }

                var probe = await proxyChecker.CheckHttp204Async(
                    checkOptions.VerificationUrl,
                    localProxy,
                    checkOptions.RequestTimeout,
                    cancellationToken).ConfigureAwait(false);
                probes.Add(probe);
            }

            quality = ServerProbeQuality.Summarize(probes);
            if (!quality.Passed)
            {
                failureKind = quality.FailureKind;
                error = quality.ErrorSanitized;
            }
            else
            {
                var measuredAt = DateTimeOffset.UtcNow;
                if (checkOptions.CheckSpeed && checkOptions.DownloadSpeedUrl is not null)
                {
                    var cachedDownload = recentHistory is null
                        ? null
                        : ServerSpeedCheckPolicy.GetFreshDownloadKbps(
                            recentHistory,
                            measuredAt,
                            checkOptions.SpeedRefreshInterval);
                    downloadKbps = cachedDownload
                        ?? await TryCheckDownloadSpeedAsync(localProxy, cancellationToken).ConfigureAwait(false);
                }

                if (checkOptions.CheckUpload && checkOptions.UploadSpeedUrl is not null)
                {
                    var cachedUpload = recentHistory is null
                        ? null
                        : ServerSpeedCheckPolicy.GetFreshUploadKbps(
                            recentHistory,
                            measuredAt,
                            checkOptions.SpeedRefreshInterval);
                    uploadKbps = cachedUpload
                        ?? await TryCheckUploadSpeedAsync(localProxy, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            failureKind = ex switch
            {
                FileNotFoundException => CheckFailureKind.ProxyUnavailable,
                NotSupportedException => CheckFailureKind.Unsupported,
                FormatException => CheckFailureKind.Unsupported,
                InvalidOperationException => CheckFailureKind.RequestFailed,
                _ => CheckFailureKind.RequestFailed,
            };
            error = ex switch
            {
                FileNotFoundException => "sing-box or required runtime file was not found.",
                NotSupportedException => "Server transport/protocol is not supported.",
                FormatException => "Invalid server configuration.",
                InvalidOperationException => "sing-box failed to start or rejected generated configuration.",
                _ => "Real server check failed.",
            };
        }
        finally
        {
            try
            {
                if (Directory.Exists(temporaryRuntime))
                {
                    Directory.Delete(temporaryRuntime, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        var proxyConnected = quality?.Passed == true;
        // The proxied HTTP 204 probe is the authoritative data-path check. The direct TCP
        // handshake is diagnostic only; WireGuard is UDP and local TCP filtering can differ
        // from the core's own connection.
        var success = proxyConnected;
        if (success)
        {
            failureKind = CheckFailureKind.None;
            error = null;
        }
        else if (tcpChecked && !tcpConnected)
        {
            failureKind = tcp.FailureKind == CheckFailureKind.None ? CheckFailureKind.TcpConnect : tcp.FailureKind;
            error = tcp.ErrorSanitized ?? error;
        }

        var proxyLatencyMs = quality?.MedianLatencyMs ?? proxy?.LatencyMs;
        return new CheckResult
        {
            ServerId = server.Id,
            CheckedAt = checkedAt,
            TcpConnected = tcpConnected,
            ProxyHttp204Connected = proxyConnected,
            Success = success,
            TcpLatencyMs = tcp.LatencyMs,
            ProxyLatencyMs = proxyLatencyMs,
            LatencyMs = proxyLatencyMs ?? tcp.LatencyMs,
            ConnectMs = proxy?.ConnectMs ?? tcp.LatencyMs,
            FirstByteMs = proxy?.FirstByteMs,
            DownloadKbps = downloadKbps,
            UploadKbps = uploadKbps,
            JitterMs = quality?.JitterMs,
            ProbeCount = quality?.ProbeCount,
            ProbeSuccessCount = quality?.ProbeSuccessCount,
            HttpStatus = quality?.HttpStatus ?? proxy?.HttpStatus,
            FailureKind = failureKind,
            ErrorSanitized = error,
        };
    }

    public async Task<IReadOnlyList<CheckResult>> CheckManyAsync(IEnumerable<ServerConfig> servers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(servers);
        var list = servers.DistinctBy(static server => server.Id).ToList();
        if (list.Count == 0)
        {
            return [];
        }

        using var gate = new SemaphoreSlim(Math.Max(1, checkOptions.MaxConcurrency), Math.Max(1, checkOptions.MaxConcurrency));
        var tasks = list.Select(async server =>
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
            catch
            {
                return CheckResult.Failed(server.Id, CheckFailureKind.RequestFailed, "Real server check failed.", tcpConnected: false);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<CheckResult>?> TryGetRecentHistoryAsync(string serverId, CancellationToken cancellationToken)
    {
        if (checkRepository is null)
        {
            return null;
        }

        try
        {
            return await checkRepository
                .GetRecentResultsAsync(serverId, SpeedHistoryLookback, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Failing to read history only disables speed reuse; the server check itself must continue.
            return null;
        }
    }

    private async Task<double?> TryCheckDownloadSpeedAsync(Uri localProxy, CancellationToken cancellationToken)
    {
        if (checkOptions.DownloadSpeedUrl is null)
        {
            return null;
        }

        try
        {
            var download = await proxyChecker.CheckDownloadSpeedAsync(
                checkOptions.DownloadSpeedUrl,
                localProxy,
                checkOptions.SpeedSampleBytes,
                checkOptions.SpeedTimeout,
                cancellationToken).ConfigureAwait(false);
            return download.Success ? download.SpeedKbps : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Speed is optional quality data and must not fail an otherwise verified server.
            return null;
        }
    }

    private async Task<double?> TryCheckUploadSpeedAsync(Uri localProxy, CancellationToken cancellationToken)
    {
        if (checkOptions.UploadSpeedUrl is null)
        {
            return null;
        }

        try
        {
            var upload = await proxyChecker.CheckUploadSpeedAsync(
                checkOptions.UploadSpeedUrl,
                localProxy,
                checkOptions.SpeedSampleBytes,
                checkOptions.SpeedTimeout,
                cancellationToken).ConfigureAwait(false);
            return upload.Success ? upload.SpeedKbps : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Speed is optional quality data and must not fail an otherwise verified server.
            return null;
        }
    }

    private async Task<ProxyHttpCheckResult> WaitForProxyVerificationAsync(Uri localProxy, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var verificationUrl = checkOptions.VerificationUrl;
        var deadline = DateTimeOffset.UtcNow + timeout + TimeSpan.FromSeconds(3);
        ProxyHttpCheckResult? last = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = deadline - DateTimeOffset.UtcNow;
            var attempt = remaining < TimeSpan.FromSeconds(3) ? remaining : TimeSpan.FromSeconds(3);
            if (attempt <= TimeSpan.Zero)
            {
                break;
            }

            last = await proxyChecker.CheckHttp204Async(verificationUrl, localProxy, attempt, cancellationToken).ConfigureAwait(false);
            if (last.IsHttp204)
            {
                return last;
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        return last ?? new ProxyHttpCheckResult { FailureKind = CheckFailureKind.Timeout, ErrorSanitized = "Check timed out." };
    }

    private static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
