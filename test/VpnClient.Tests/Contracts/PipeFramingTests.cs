using System.Text.Json;
using VpnClient.Contracts;

namespace VpnClient.Tests.Contracts;

public sealed class PipeFramingTests
{
    [Fact]
    public async Task RoundTripsMessagesAndRejectsOversizedFrames()
    {
        await using var stream = new MemoryStream();
        var request = new IpcRequest { Id = "1", Command = IpcCommands.GetStatus };
        await PipeFraming.WriteMessageAsync(stream, request);
        stream.Position = 0;
        var read = await PipeFraming.ReadMessageAsync<IpcRequest>(stream);
        Assert.NotNull(read);
        Assert.Equal(request.Id, read.Id);
        Assert.Equal(request.Command, read.Command);

        await using var invalid = new MemoryStream();
        var length = new byte[4];
        BitConverter.GetBytes(Ipc.MaxMessageBytes + 1).CopyTo(length, 0);
        await invalid.WriteAsync(length);
        invalid.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => PipeFraming.ReadMessageAsync<IpcRequest>(invalid));
    }

    [Fact]
    public async Task RoundTripsServerListSizedPayloadAboveOneMegabyte()
    {
        var payload = new string('x', 3 * 1024 * 1024);
        var response = new IpcResponse
        {
            Id = "large",
            Ok = true,
            Payload = JsonSerializer.SerializeToElement(payload),
        };
        await using var stream = new MemoryStream();
        await PipeFraming.WriteMessageAsync(stream, response);
        Assert.True(stream.Length > 1024 * 1024);
        stream.Position = 0;

        var read = await PipeFraming.ReadMessageAsync<IpcResponse>(stream);

        Assert.NotNull(read);
        Assert.Equal("large", read.Id);
        Assert.Equal(payload, read.Payload?.GetString());
    }

    [Fact]
    public async Task RoundTripsServerListSizedPayloadAboveSixteenMegabytes()
    {
        // The live pool produces a ListServers response above the old 16 MB frame cap.
        var payload = new string('x', 17 * 1024 * 1024);
        var response = new IpcResponse
        {
            Id = "huge",
            Ok = true,
            Payload = JsonSerializer.SerializeToElement(payload),
        };
        await using var stream = new MemoryStream();
        await PipeFraming.WriteMessageAsync(stream, response);
        Assert.True(stream.Length > 16 * 1024 * 1024);
        stream.Position = 0;

        var read = await PipeFraming.ReadMessageAsync<IpcResponse>(stream);

        Assert.NotNull(read);
        Assert.Equal("huge", read.Id);
        Assert.Equal(payload.Length, read.Payload?.GetString()?.Length);
    }

    [Fact]
    public async Task PartialLengthAndPayloadFailClosed()
    {
        await using var partialLength = new MemoryStream([1, 0]);
        await Assert.ThrowsAnyAsync<Exception>(() => PipeFraming.ReadMessageAsync<IpcRequest>(partialLength));
        await using var empty = new MemoryStream();
        Assert.Null(await PipeFraming.ReadMessageAsync<IpcRequest>(empty));
    }
}
