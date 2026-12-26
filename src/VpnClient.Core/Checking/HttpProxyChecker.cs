using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace VpnClient.Core.Checking;

public sealed class HttpProxyChecker : IProxyHttpChecker
{
    public Task<ProxyHttpCheckResult> CheckHttp204Async(
        Uri verificationUrl,
        Uri? proxyUri,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ValidateProxyUri(proxyUri);
        return CheckHttp204CoreAsync(verificationUrl, proxyUri, useProxy: true, timeout, cancellationToken);
    }

    public Task<ProxyHttpCheckResult> CheckDirectHttp204Async(
        Uri verificationUrl,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        return CheckHttp204CoreAsync(verificationUrl, proxyUri: null, useProxy: false, timeout, cancellationToken);
    }

    private static async Task<ProxyHttpCheckResult> CheckHttp204CoreAsync(
        Uri verificationUrl,
        Uri? proxyUri,
        bool useProxy,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verificationUrl);
        ValidateHttpUri(verificationUrl);

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var client = CreateClient(proxyUri, timeout, useProxy);
            using var request = new HttpRequestMessage(HttpMethod.Get, verificationUrl);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            request.Headers.Pragma.ParseAdd("no-cache");
            request.Headers.UserAgent.ParseAdd("VpnClient-HealthCheck/1.0");

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token).ConfigureAwait(false);
            var firstByteMs = checked((int)Math.Min(stopwatch.ElapsedMilliseconds, int.MaxValue));
            stopwatch.Stop();

            var status = (int)response.StatusCode;
            var isHttp204 = response.StatusCode == HttpStatusCode.NoContent;
            return new ProxyHttpCheckResult
            {
                IsHttp204 = isHttp204,
                LatencyMs = checked((int)Math.Min(stopwatch.ElapsedMilliseconds, int.MaxValue)),
                FirstByteMs = firstByteMs,
                HttpStatus = status,
                FailureKind = isHttp204 ? CheckFailureKind.None : CheckFailureKind.UnexpectedStatus,
                ErrorSanitized = isHttp204 ? null : $"Verification returned HTTP {status}, expected HTTP 204.",
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new ProxyHttpCheckResult { FailureKind = CheckFailureKind.Timeout, ErrorSanitized = "HTTP verification timed out." };
        }
        catch (HttpRequestException ex)
        {
            var failure = DescribeRequestFailure(ex, useProxy);
            return new ProxyHttpCheckResult
            {
                FailureKind = failure.Kind,
                ErrorSanitized = failure.Message,
            };
        }
        catch (IOException)
        {
            return new ProxyHttpCheckResult
            {
                FailureKind = useProxy ? CheckFailureKind.ProxyUnavailable : CheckFailureKind.RequestFailed,
                ErrorSanitized = useProxy
                    ? "Proxy connection was interrupted."
                    : "Verification connection was interrupted.",
            };
        }
        catch (UriFormatException)
        {
            return new ProxyHttpCheckResult { FailureKind = CheckFailureKind.Unsupported, ErrorSanitized = "Invalid check or proxy URL." };
        }
    }

    public async Task<SpeedCheckResult> CheckDownloadSpeedAsync(
        Uri downloadUrl,
        Uri? proxyUri,
        int maxBytes,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(downloadUrl);
        ValidateProxyUri(proxyUri);
        ValidateHttpUri(downloadUrl);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        try
        {
            using var client = CreateClient(proxyUri, timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            request.Headers.UserAgent.ParseAdd("VpnClient-SpeedCheck/1.0");
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return SpeedCheckResult.Failed(CheckFailureKind.RequestFailed, "Download speed endpoint returned an error.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutSource.Token).ConfigureAwait(false);
            var buffer = new byte[32 * 1024];
            var totalRead = 0;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                while (totalRead < maxBytes)
                {
                    var wanted = Math.Min(buffer.Length, maxBytes - totalRead);
                    var read = await stream.ReadAsync(buffer.AsMemory(0, wanted), timeoutSource.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    totalRead += read;
                }

                stopwatch.Stop();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                stopwatch.Stop();
                if (totalRead == 0)
                {
                    return SpeedCheckResult.Failed(CheckFailureKind.Timeout, "Download speed check timed out.");
                }

                // A partial sample still measures how slow the server is.
            }

            if (totalRead == 0)
            {
                return new SpeedCheckResult { Success = true, SpeedKbps = null, FailureKind = CheckFailureKind.None };
            }

            var elapsedSeconds = Math.Max(stopwatch.Elapsed.TotalSeconds, 0.000001);
            return new SpeedCheckResult
            {
                Success = true,
                SpeedKbps = totalRead * 8.0 / elapsedSeconds / 1000.0,
                FailureKind = CheckFailureKind.None,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return SpeedCheckResult.Failed(CheckFailureKind.Timeout, "Download speed check timed out.");
        }
        catch (HttpRequestException)
        {
            return SpeedCheckResult.Failed(CheckFailureKind.RequestFailed, "Download speed request failed.");
        }
        catch (IOException)
        {
            return SpeedCheckResult.Failed(CheckFailureKind.RequestFailed, "Download speed read failed.");
        }
        catch (InvalidOperationException)
        {
            return SpeedCheckResult.Failed(CheckFailureKind.RequestFailed, "Download speed request failed.");
        }
    }

    public async Task<SpeedCheckResult> CheckUploadSpeedAsync(
        Uri uploadUrl,
        Uri? proxyUri,
        int bytes,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uploadUrl);
        ValidateProxyUri(proxyUri);
        ValidateHttpUri(uploadUrl);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);

        try
        {
            using var client = CreateClient(proxyUri, timeout);
            var payload = new byte[bytes];
            using var request = new HttpRequestMessage(HttpMethod.Post, uploadUrl);
            request.Headers.UserAgent.ParseAdd("VpnClient-SpeedCheck/1.0");
            request.Content = new ByteArrayContent(payload);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);

            var stopwatch = Stopwatch.StartNew();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token).ConfigureAwait(false);
            stopwatch.Stop();
            if (!response.IsSuccessStatusCode)
            {
                return SpeedCheckResult.Failed(CheckFailureKind.RequestFailed, "Upload speed endpoint returned an error.");
            }

            var elapsedSeconds = Math.Max(stopwatch.Elapsed.TotalSeconds, 0.000001);
            return new SpeedCheckResult
            {
                Success = true,
                SpeedKbps = bytes * 8.0 / elapsedSeconds / 1000.0,
                FailureKind = CheckFailureKind.None,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return SpeedCheckResult.Failed(CheckFailureKind.Timeout, "Upload speed check timed out.");
        }
        catch (HttpRequestException)
        {
            return SpeedCheckResult.Failed(CheckFailureKind.RequestFailed, "Upload speed request failed.");
        }
        catch (IOException)
        {
            return SpeedCheckResult.Failed(CheckFailureKind.RequestFailed, "Upload speed request failed.");
        }
        catch (InvalidOperationException)
        {
            return SpeedCheckResult.Failed(CheckFailureKind.RequestFailed, "Upload speed request failed.");
        }
    }

    private static HttpClient CreateClient(Uri? proxyUri, TimeSpan timeout, bool useProxy = true)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = timeout,
            PooledConnectionLifetime = TimeSpan.Zero,
            PooledConnectionIdleTimeout = TimeSpan.Zero,
            AutomaticDecompression = DecompressionMethods.None,
            SslOptions = new SslClientAuthenticationOptions { CertificateRevocationCheckMode = X509RevocationMode.Online },
            UseProxy = useProxy,
            Proxy = proxyUri is null ? null : new WebProxy(proxyUri),
        };
        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    private static bool IsTlsError(HttpRequestException exception)
    {
        if (exception.InnerException is System.Security.Authentication.AuthenticationException or System.Security.Cryptography.CryptographicException)
        {
            return true;
        }

        return exception.HttpRequestError == HttpRequestError.SecureConnectionError;
    }

    private static (CheckFailureKind Kind, string Message) DescribeRequestFailure(HttpRequestException exception, bool useProxy)
    {
        if (IsTlsError(exception))
        {
            return (CheckFailureKind.Tls, "TLS negotiation failed.");
        }

        if (exception.HttpRequestError == HttpRequestError.ProxyTunnelError)
        {
            return (CheckFailureKind.ProxyUnavailable, "Proxy tunnel request failed.");
        }

        if (exception.HttpRequestError == HttpRequestError.NameResolutionError)
        {
            return (CheckFailureKind.Dns, useProxy
                ? "Proxy host name could not be resolved."
                : "Verification host name could not be resolved.");
        }

        if (exception.HttpRequestError == HttpRequestError.ConnectionError)
        {
            var socketError = (exception.InnerException as SocketException)?.SocketErrorCode;
            if (socketError == SocketError.TimedOut)
            {
                return (CheckFailureKind.Timeout, useProxy
                    ? "Proxy connection timed out."
                    : "Verification endpoint connection timed out.");
            }

            var prefix = useProxy ? "Proxy" : "Verification endpoint";
            var message = socketError switch
            {
                SocketError.ConnectionRefused => prefix + " connection refused.",
                SocketError.ConnectionReset or SocketError.ConnectionAborted => prefix + " connection was reset.",
                _ => prefix + " connection failed.",
            };
            return (useProxy ? CheckFailureKind.ProxyUnavailable : CheckFailureKind.RequestFailed, message);
        }

        if (exception.HttpRequestError is HttpRequestError.HttpProtocolError
            or HttpRequestError.InvalidResponse
            or HttpRequestError.ResponseEnded
            or HttpRequestError.VersionNegotiationError)
        {
            return (CheckFailureKind.RequestFailed, "Verification endpoint returned an invalid HTTP response.");
        }

        return useProxy
            ? (CheckFailureKind.ProxyUnavailable, $"HTTP request through proxy failed ({exception.HttpRequestError}).")
            : (CheckFailureKind.RequestFailed, $"HTTP verification request failed ({exception.HttpRequestError}).");
    }

    private static void ValidateProxyUri(Uri? proxyUri)
    {
        if (proxyUri is null)
        {
            return;
        }

        if (!proxyUri.IsAbsoluteUri
            || (proxyUri.Scheme != Uri.UriSchemeHttp
                && proxyUri.Scheme != Uri.UriSchemeHttps
                && !proxyUri.Scheme.Equals("socks4", StringComparison.OrdinalIgnoreCase)
                && !proxyUri.Scheme.Equals("socks5", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UriFormatException("Unsupported proxy URI.");
        }
    }

    private static void ValidateHttpUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new UriFormatException("Only HTTP/HTTPS check URLs are supported.");
        }
    }
}
