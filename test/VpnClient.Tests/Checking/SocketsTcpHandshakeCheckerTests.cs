using System.Net;
using System.Net.Sockets;
using VpnClient.Core.Checking;

namespace VpnClient.Tests.Checking;

public sealed class SocketsTcpHandshakeCheckerTests
{
    [Fact]
    public async Task PerformsRealTcpHandshakeWithTimeout()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var acceptTask = listener.AcceptTcpClientAsync();
        try
        {
            var checker = new SocketsTcpHandshakeChecker();
            var result = await checker.CheckAsync("127.0.0.1", port, TimeSpan.FromSeconds(3));
            Assert.True(result.Connected);
            Assert.NotNull(result.LatencyMs);
            var accepted = await acceptTask.WaitAsync(TimeSpan.FromSeconds(3));
            accepted.Dispose();
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ClosedPortFailsWithoutLeakingExceptionDetails()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var checker = new SocketsTcpHandshakeChecker();
        var result = await checker.CheckAsync("127.0.0.1", port, TimeSpan.FromSeconds(1));
        Assert.False(result.Connected);
        Assert.NotEqual(CheckFailureKind.None, result.FailureKind);
    }
}
