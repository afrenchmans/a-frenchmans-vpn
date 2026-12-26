using System.IO.Pipes;
using VpnClient.Contracts;

namespace VpnClient.Tests.Contracts;

public sealed class IpcClientTests
{
    [Fact]
    public async Task SendAsyncReportsTimeoutSeparatelyFromCallerCancellation()
    {
        var pipeName = "VpnClientTest." + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
        var accepted = server.WaitForConnectionAsync();
        var client = new IpcClient(pipeName);

        var pending = client.SendAsync(IpcCommands.Ping, timeout: TimeSpan.FromMilliseconds(400));
        await accepted.WaitAsync(TimeSpan.FromSeconds(5));

        var exception = await Assert.ThrowsAsync<IpcTimeoutException>(() => pending);

        Assert.Equal(IpcCommands.Ping, exception.Command);
        Assert.Equal(TimeSpan.FromMilliseconds(400), exception.Timeout);
    }

    [Fact]
    public async Task SendAsyncKeepsCallerCancellationAsOperationCanceled()
    {
        var pipeName = "VpnClientTest." + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
        var accepted = server.WaitForConnectionAsync();
        var client = new IpcClient(pipeName);
        using var cancellation = new CancellationTokenSource();

        var pending = client.SendAsync(IpcCommands.Ping, timeout: TimeSpan.FromSeconds(5), cancellationToken: cancellation.Token);
        await accepted.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task SendAsyncRejectsNonPositiveFiniteTimeouts()
    {
        var client = new IpcClient("VpnClientTest." + Guid.NewGuid().ToString("N"));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.SendAsync(IpcCommands.Ping, timeout: TimeSpan.Zero));
    }
}
