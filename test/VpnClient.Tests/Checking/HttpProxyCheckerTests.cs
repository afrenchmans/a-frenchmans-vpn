using System.Net;
using System.Net.Sockets;
using VpnClient.Core.Checking;

namespace VpnClient.Tests.Checking;

public sealed class HttpProxyCheckerTests
{
    [Fact]
    public async Task RealHttp204ThroughProxySucceeds()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        var proxyResponse = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            context.Response.StatusCode = 204;
            context.Response.Close();
        });

        var checker = new HttpProxyChecker();
        var result = await checker.CheckHttp204Async(
            new Uri("http://example.invalid/generate_204"),
            new Uri($"http://127.0.0.1:{port}"),
            TimeSpan.FromSeconds(5));

        await proxyResponse.WaitAsync(TimeSpan.FromSeconds(5));
        listener.Stop();

        Assert.True(result.IsHttp204, result.ErrorSanitized);
        Assert.Equal(204, result.HttpStatus);
        Assert.NotNull(result.LatencyMs);
        Assert.NotNull(result.FirstByteMs);
        Assert.Equal(CheckFailureKind.None, result.FailureKind);
    }

    [Fact]
    public async Task OtherStatusCodesAreNotAcceptedAsSuccess()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        var proxyResponse = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            context.Response.StatusCode = 200;
            context.Response.ContentLength64 = 0;
            context.Response.Close();
        });

        var checker = new HttpProxyChecker();
        var result = await checker.CheckHttp204Async(
            new Uri("http://example.invalid/generate_204"),
            new Uri($"http://127.0.0.1:{port}"),
            TimeSpan.FromSeconds(5));

        await proxyResponse.WaitAsync(TimeSpan.FromSeconds(5));
        listener.Stop();

        Assert.False(result.IsHttp204);
        Assert.Equal(200, result.HttpStatus);
        Assert.Equal(CheckFailureKind.UnexpectedStatus, result.FailureKind);
        Assert.Contains("HTTP 200", result.ErrorSanitized);
        Assert.Contains("204", result.ErrorSanitized);
    }

    [Fact]
    public async Task RefusedProxyReportsProxyUnavailable()
    {
        var port = GetFreePort();
        var checker = new HttpProxyChecker();

        var result = await checker.CheckHttp204Async(
            new Uri("http://example.invalid/generate_204"),
            new Uri($"http://127.0.0.1:{port}"),
            TimeSpan.FromSeconds(5));

        Assert.False(result.IsHttp204);
        Assert.Equal(CheckFailureKind.ProxyUnavailable, result.FailureKind);
        Assert.Contains("Proxy", result.ErrorSanitized);
        Assert.Contains("refused", result.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RefusedDirectVerificationReportsRequestFailed()
    {
        var port = GetFreePort();
        var checker = new HttpProxyChecker();

        var result = await checker.CheckDirectHttp204Async(
            new Uri($"http://127.0.0.1:{port}/generate_204"),
            TimeSpan.FromSeconds(5));

        Assert.False(result.IsHttp204);
        Assert.Equal(CheckFailureKind.RequestFailed, result.FailureKind);
        Assert.Contains("Verification endpoint", result.ErrorSanitized);
        Assert.Contains("refused", result.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DownloadSpeedThroughProxyMeasuresPayloadHandlesEmptyBodyAndEndpointErrors()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        var payload = new byte[64 * 1024];
        Array.Fill(payload, (byte)0x5A);
        var proxyTask = Task.Run(async () =>
        {
            for (var index = 0; index < 3; index++)
            {
                var context = await listener.GetContextAsync();
                if (index == 0)
                {
                    context.Response.StatusCode = 200;
                    context.Response.ContentLength64 = payload.Length;
                    await context.Response.OutputStream.WriteAsync(payload, CancellationToken.None);
                }
                else if (index == 1)
                {
                    context.Response.StatusCode = 200;
                    context.Response.ContentLength64 = 0;
                }
                else
                {
                    context.Response.StatusCode = 503;
                    context.Response.ContentLength64 = 0;
                }

                context.Response.Close();
            }
        });

        var checker = new HttpProxyChecker();
        var proxyUri = new Uri($"http://127.0.0.1:{port}");
        var measured = await checker.CheckDownloadSpeedAsync(
            new Uri("http://example.invalid/payload"),
            proxyUri,
            payload.Length,
            TimeSpan.FromSeconds(5));
        var empty = await checker.CheckDownloadSpeedAsync(
            new Uri("http://example.invalid/empty"),
            proxyUri,
            payload.Length,
            TimeSpan.FromSeconds(5));
        var failed = await checker.CheckDownloadSpeedAsync(
            new Uri("http://example.invalid/error"),
            proxyUri,
            payload.Length,
            TimeSpan.FromSeconds(5));

        await proxyTask.WaitAsync(TimeSpan.FromSeconds(5));
        listener.Stop();

        Assert.True(measured.Success);
        Assert.NotNull(measured.SpeedKbps);
        Assert.True(measured.SpeedKbps > 0);
        Assert.True(empty.Success);
        Assert.Null(empty.SpeedKbps);
        Assert.False(failed.Success);
        Assert.Equal(CheckFailureKind.RequestFailed, failed.FailureKind);
    }

    [Fact]
    public async Task SlowDownloadReturnsPartialSpeedWhenTimeoutOccursAfterBodyStarts()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var release = new CancellationTokenSource();
        var payload = new byte[64 * 1024];
        Array.Fill(payload, (byte)0x33);
        var responseTask = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            context.Response.StatusCode = 200;
            context.Response.ContentLength64 = 1_000_000;
            await context.Response.OutputStream.WriteAsync(payload, CancellationToken.None);
            await context.Response.OutputStream.FlushAsync(CancellationToken.None);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), release.Token);
            }
            catch (OperationCanceledException)
            {
            }

            context.Response.Abort();
        });

        try
        {
            var checker = new HttpProxyChecker();
            var result = await checker.CheckDownloadSpeedAsync(
                new Uri("http://example.invalid/slow"),
                new Uri($"http://127.0.0.1:{port}"),
                maxBytes: 1_000_000,
                timeout: TimeSpan.FromMilliseconds(500));

            Assert.True(result.Success);
            Assert.NotNull(result.SpeedKbps);
            Assert.True(result.SpeedKbps > 0);
        }
        finally
        {
            release.Cancel();
            await responseTask.WaitAsync(TimeSpan.FromSeconds(5));
            listener.Stop();
        }
    }

    [Fact]
    public async Task DownloadTimeoutBeforeAnyBodyBytesFailsWithTimeout()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var release = new CancellationTokenSource();
        var responseTask = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            context.Response.StatusCode = 200;
            context.Response.ContentLength64 = 1024;
            await context.Response.OutputStream.FlushAsync(CancellationToken.None);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), release.Token);
            }
            catch (OperationCanceledException)
            {
            }

            context.Response.Abort();
        });

        try
        {
            var checker = new HttpProxyChecker();
            var result = await checker.CheckDownloadSpeedAsync(
                new Uri("http://example.invalid/stalled"),
                new Uri($"http://127.0.0.1:{port}"),
                maxBytes: 1024,
                timeout: TimeSpan.FromMilliseconds(400));

            Assert.False(result.Success);
            Assert.Equal(CheckFailureKind.Timeout, result.FailureKind);
        }
        finally
        {
            release.Cancel();
            await responseTask.WaitAsync(TimeSpan.FromSeconds(5));
            listener.Stop();
        }
    }

    [Fact]
    public async Task UploadSpeedThroughProxyMeasuresPostedBodyAndReportsEndpointErrors()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var proxyTask = Task.Run(async () =>
        {
            for (var index = 0; index < 2; index++)
            {
                var context = await listener.GetContextAsync();
                await context.Request.InputStream.CopyToAsync(Stream.Null);
                context.Response.StatusCode = index == 0 ? 200 : 500;
                context.Response.ContentLength64 = 0;
                context.Response.Close();
            }
        });

        try
        {
            var checker = new HttpProxyChecker();
            var proxyUri = new Uri($"http://127.0.0.1:{port}");
            var measured = await checker.CheckUploadSpeedAsync(
                new Uri("http://example.invalid/up"),
                proxyUri,
                bytes: 64 * 1024,
                timeout: TimeSpan.FromSeconds(5));
            var failed = await checker.CheckUploadSpeedAsync(
                new Uri("http://example.invalid/up"),
                proxyUri,
                bytes: 1024,
                timeout: TimeSpan.FromSeconds(5));
            await proxyTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(measured.Success);
            Assert.NotNull(measured.SpeedKbps);
            Assert.True(measured.SpeedKbps > 0);
            Assert.False(failed.Success);
            Assert.Equal(CheckFailureKind.RequestFailed, failed.FailureKind);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
