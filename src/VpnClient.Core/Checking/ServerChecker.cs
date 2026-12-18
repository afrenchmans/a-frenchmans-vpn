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
            var tcp = await _tcpChecker.CheckAsync(server.Host, server.Port, _options.ConnectTimeout, overallTimeout.Token).ConfigureAwait(false);
            var proxyUri = _options.ProxyResolver?.Invoke(server) ?? _options.ProxyUri;
            var proxy = await _proxyChecker.CheckHttp204Async(
                _options.VerificationUrl,
                proxyUri,
                _options.RequestTimeout,
                overallTimeout.Token).ConfigureAwait(false);

            var tcpConnected = tcp.Connected;
            var proxyConnected = proxy.IsHttp204;
            var verificationSucceeded = tcpConnected && proxyConnected;
            double? downloadKbps = null;
            double? uploadKbps = null;

            if (proxyConnected && _options.CheckSpeed)
            {
                var downloadUrl = _options.DownloadSpeedUrl ?? _options.VerificationUrl;
                var download = await _proxyChecker.CheckDownloadSpeedAsync(
                    downloadUrl,
                    proxyUri,
                    _options.SpeedSampleBytes,
                    _options.SpeedTimeout,
                    overallTimeout.Token).ConfigureAwait(false);
                if (download.Success)
                {
                    downloadKbps = download.SpeedKbps;
                }
            }

            if (proxyConnected && _options.CheckUpload && _options.UploadSpeedUrl is not null)
            {
                var upload = await _proxyChecker.CheckUploadSpeedAsync(
                    _options.UploadSpeedUrl,
                    proxyUri,
                    _options.SpeedSampleBytes,
                    _options.SpeedTimeout,
                    overallTimeout.Token).ConfigureAwait(false);
                if (upload.Success)
                {
                    uploadKbps = upload.SpeedKbps;
                }
            }

            var latencyMs = proxy.LatencyMs ?? tcp.LatencyMs;
            var failureKind = verificationSucceeded ? CheckFailureKind.None : DetermineFailure(tcp, proxy, tcpConnected, proxyConnected);
            return new CheckResult
            {
                ServerId = server.Id,
                CheckedAt = checkedAt,
                TcpConnected = tcpConnected,
                ProxyHttp204Connected = proxyConnected,
                Success = verificationSucceeded,
                TcpLatencyMs = tcp.LatencyMs,
                ProxyLatencyMs = proxy.LatencyMs,
                LatencyMs = latencyMs,
                ConnectMs = proxy.ConnectMs ?? tcp.LatencyMs,
                FirstByteMs = proxy.FirstByteMs,
                DownloadKbps = downloadKbps,
                UploadKbps = uploadKbps,
                HttpStatus = proxy.HttpStatus,
                FailureKind = failureKind,
                ErrorSanitized = verificationSucceeded ? null : BuildError(tcp, proxy),
            };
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

    private static CheckFailureKind DetermineFailure(TcpCheckResult tcp, ProxyHttpCheckResult proxy, bool tcpConnected, bool proxyConnected)
    {
        if (!tcpConnected)
        {
            return tcp.FailureKind == CheckFailureKind.None ? CheckFailureKind.TcpConnect : tcp.FailureKind;
        }

        if (!proxyConnected)
        {
            return proxy.FailureKind == CheckFailureKind.None ? CheckFailureKind.UnexpectedStatus : proxy.FailureKind;
        }

        return CheckFailureKind.RequestFailed;
    }

    private static string BuildError(TcpCheckResult tcp, ProxyHttpCheckResult proxy)
    {
        var pieces = new[] { tcp.ErrorSanitized, proxy.ErrorSanitized }
            .Where(static message => !string.IsNullOrWhiteSpace(message));
        var message = string.Join(" ", pieces);
        return message.Length == 0 ? "Server check failed." : SensitiveDataSanitizer.Sanitize(message);
    }
}
