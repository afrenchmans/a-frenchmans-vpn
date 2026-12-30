using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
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

        using var overallTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        overallTimeout.CancelAfter(checkOptions.OverallTimeout);
        var checkToken = overallTimeout.Token;

        var tcp = new TcpCheckResult { Connected = false };
        var tcpChecked = ServerTransport.UsesTcpHandshake(server.Protocol);
        var tcpConnected = false;
        string? temporaryRuntime = null;
        ProxyHttpCheckResult? proxy = null;
        ServerProbeQualitySummary? quality = null;
        var failureKind = CheckFailureKind.None;
        string? error = null;
        double? downloadKbps = null;
        double? uploadKbps = null;
        DateTimeOffset? speedMeasuredAt = null;

        try
        {
            tcp = tcpChecked
                ? await tcpChecker.CheckAsync(server.Host, server.Port, checkOptions.ConnectTimeout, checkToken).ConfigureAwait(false)
                : new TcpCheckResult { Connected = false };
            tcpConnected = tcp.Connected;

            var localPort = GetFreeLoopbackPort();
            var localProxy = new Uri($"http://127.0.0.1:{localPort}");
            temporaryRuntime = Path.Combine(coreOptions.RuntimeDirectory, "probes", Guid.NewGuid().ToString("N"));
            var rendered = SingBoxConfigRenderer.RenderProbe(server, localPort);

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
            await core.StartAsync(rendered, requireWintun: false, cancellationToken: checkToken).ConfigureAwait(false);

            proxy = await WaitForProxyVerificationAsync(core, localProxy, checkOptions.RequestTimeout, checkToken).ConfigureAwait(false);
            var targets = checkOptions.VerificationUrls;
            var probesByTarget = new List<ProxyHttpCheckResult>[targets.Count];
            for (var index = 0; index < targets.Count; index++)
            {
                probesByTarget[index] = [];
            }

            probesByTarget[0].Add(proxy);
            var verificationStopped = false;
            for (var round = 0; round < checkOptions.StabilityProbes && !verificationStopped; round++)
            {
                for (var index = 0; index < targets.Count; index++)
                {
                    var probes = probesByTarget[index];
                    if (!ServerProbeQuality.CanStillPass(
                        checkOptions.StabilityProbes,
                        probes.Count,
                        probes.Count(static probe => probe.IsHttp204)))
                    {
                        verificationStopped = true;
                        break;
                    }

                    if (round == 0 && index == 0)
                    {
                        // The first target was already probed while waiting for the proxy to come up.
                        continue;
                    }

                    var probe = await proxyChecker.CheckHttp204Async(
                        targets[index],
                        localProxy,
                        checkOptions.RequestTimeout,
                        checkToken).ConfigureAwait(false);
                    probes.Add(probe);
                    if (!ServerProbeQuality.CanStillPass(
                        checkOptions.StabilityProbes,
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

            quality = ServerProbeQuality.SummarizeTargets(targetProbes);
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
                        : ServerSpeedCheckPolicy.GetFreshDownloadSample(
                            recentHistory,
                            measuredAt,
                            checkOptions.SpeedRefreshInterval);
                    if (cachedDownload is { } downloadSample)
                    {
                        downloadKbps = downloadSample.Kbps;
                        speedMeasuredAt = Latest(speedMeasuredAt, downloadSample.MeasuredAt);
                    }
                    else
                    {
                        downloadKbps = await TryCheckDownloadSpeedAsync(localProxy, checkToken, cancellationToken).ConfigureAwait(false);
                        if (downloadKbps is > 0)
                        {
                            speedMeasuredAt = Latest(speedMeasuredAt, DateTimeOffset.UtcNow);
                        }
                    }
                }

                if (checkOptions.CheckUpload && checkOptions.UploadSpeedUrl is not null)
                {
                    var cachedUpload = recentHistory is null
                        ? null
                        : ServerSpeedCheckPolicy.GetFreshUploadSample(
                            recentHistory,
                            measuredAt,
                            checkOptions.SpeedRefreshInterval);
                    if (cachedUpload is { } uploadSample)
                    {
                        uploadKbps = uploadSample.Kbps;
                        speedMeasuredAt = Latest(speedMeasuredAt, uploadSample.MeasuredAt);
                    }
                    else
                    {
                        uploadKbps = await TryCheckUploadSpeedAsync(localProxy, checkToken, cancellationToken).ConfigureAwait(false);
                        if (uploadKbps is > 0)
                        {
                            speedMeasuredAt = Latest(speedMeasuredAt, DateTimeOffset.UtcNow);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            failureKind = CheckFailureKind.Timeout;
            error = "Server check timed out.";
        }
        catch (Exception ex)
        {
            (failureKind, error) = ClassifyException(ex);
        }
        finally
        {
            if (temporaryRuntime is not null)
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
            SpeedMeasuredAt = speedMeasuredAt,
            JitterMs = quality?.JitterMs,
            ProbeCount = quality?.ProbeCount,
            ProbeSuccessCount = quality?.ProbeSuccessCount,
            HttpStatus = quality?.HttpStatus ?? proxy?.HttpStatus,
            FailureKind = failureKind,
            ErrorSanitized = error,
        }.WithoutMetricsOnFailure();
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
            catch (Exception ex)
            {
                var (failureKind, error) = ClassifyException(ex);
                return CheckResult.Failed(server.Id, failureKind, error, tcpConnected: false);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static (CheckFailureKind Kind, string Error) ClassifyException(Exception exception)
    {
        static string DetailOr(string? detail, string fallback)
        {
            var cleaned = SingBoxProcess.CleanDiagnosticText(detail, 300);
            return cleaned.Length == 0 ? fallback : cleaned;
        }

        return exception switch
        {
            FileNotFoundException => (CheckFailureKind.ProxyUnavailable, "sing-box or required runtime file was not found."),
            Win32Exception => (CheckFailureKind.ProxyUnavailable, "sing-box could not be started."),
            UnauthorizedAccessException => (CheckFailureKind.RequestFailed, "sing-box files or runtime directory are not accessible."),
            IOException => (CheckFailureKind.RequestFailed, "sing-box runtime files could not be accessed."),
            TimeoutException timeoutException => (CheckFailureKind.Timeout, DetailOr(timeoutException.Message, "Server check timed out.")),
            NotSupportedException notSupportedException => (CheckFailureKind.Unsupported, DetailOr(notSupportedException.Message, "Server transport/protocol is not supported.")),
            ArgumentException argumentException => (CheckFailureKind.Unsupported, "Invalid server configuration: " + DetailOr(argumentException.Message, "missing or invalid server parameter.")),
            FormatException => (CheckFailureKind.Unsupported, "Invalid server configuration."),
            JsonException => (CheckFailureKind.Unsupported, "Invalid server configuration."),
            InvalidOperationException invalidOperationException => (CheckFailureKind.RequestFailed, DetailOr(invalidOperationException.Message, "sing-box failed to start or rejected generated configuration.")),
            HttpRequestException => (CheckFailureKind.RequestFailed, "HTTP verification request failed."),
            _ => (CheckFailureKind.RequestFailed, "Real server check failed (" + exception.GetType().Name + ")."),
        };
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

    private async Task<double?> TryCheckDownloadSpeedAsync(
        Uri localProxy,
        CancellationToken operationToken,
        CancellationToken userToken)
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
                operationToken).ConfigureAwait(false);
            return download.Success ? download.SpeedKbps : null;
        }
        catch (OperationCanceledException) when (userToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Speed is optional quality data and must not fail an otherwise verified server:
            // even when the check's overall timeout elapses during the transfer, keep the
            // reachability success and simply leave this speed sample empty.
            return null;
        }
    }

    private async Task<double?> TryCheckUploadSpeedAsync(
        Uri localProxy,
        CancellationToken operationToken,
        CancellationToken userToken)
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
                operationToken).ConfigureAwait(false);
            return upload.Success ? upload.SpeedKbps : null;
        }
        catch (OperationCanceledException) when (userToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Speed is optional quality data and must not fail an otherwise verified server.
            return null;
        }
    }

    private static DateTimeOffset Latest(DateTimeOffset? current, DateTimeOffset candidate) =>
        current is null || candidate > current.Value ? candidate : current.Value;

    private async Task<ProxyHttpCheckResult> WaitForProxyVerificationAsync(
        SingBoxProcess core,
        Uri localProxy,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        // The first target also serves as the proxy-readiness probe: keep retrying it until
        // the temporary core accepts connections and forwards traffic. Remaining targets are
        // checked by the multi-target probing loop once the proxy is ready.
        var verificationUrl = checkOptions.VerificationUrls[0];
        var deadline = DateTimeOffset.UtcNow + timeout + TimeSpan.FromSeconds(3);
        ProxyHttpCheckResult? last = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!core.IsRunning)
            {
                return new ProxyHttpCheckResult
                {
                    FailureKind = CheckFailureKind.ProxyUnavailable,
                    ErrorSanitized = "sing-box exited before proxy verification.",
                };
            }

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
