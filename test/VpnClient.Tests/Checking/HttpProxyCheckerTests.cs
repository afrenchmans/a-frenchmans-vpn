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
