using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VpnClient.Contracts;

public sealed class IpcClient
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private readonly string _pipeName;

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public IpcClient(string pipeName = Ipc.PipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
    }

    public async Task<IpcResponse> SendAsync(
        string command,
        JsonElement payload = default,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var id = Guid.NewGuid().ToString("N");
        var request = new IpcRequest
        {
            Id = id,
            ProtocolVersion = Ipc.ProtocolVersion,
            Command = command,
            Payload = payload.ValueKind == JsonValueKind.Undefined ? EmptyObject() : payload,
            Timestamp = DateTimeOffset.UtcNow,
        };

        var effectiveTimeout = timeout ?? DefaultTimeout;
        if (effectiveTimeout != Timeout.InfiniteTimeSpan && effectiveTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be positive or Timeout.InfiniteTimeSpan.");
        }

        await using var pipe = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (effectiveTimeout != Timeout.InfiniteTimeSpan)
        {
            timeoutSource.CancelAfter(effectiveTimeout);
        }

        IpcResponse response;
        try
        {
            await pipe.ConnectAsync(timeoutSource.Token).ConfigureAwait(false);
            await PipeFraming.WriteMessageAsync(pipe, request, timeoutSource.Token).ConfigureAwait(false);
            response = await PipeFraming.ReadMessageAsync<IpcResponse>(pipe, timeoutSource.Token).ConfigureAwait(false)
                ?? throw new EndOfStreamException("Service closed IPC pipe.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeoutSource.IsCancellationRequested)
        {
            throw new IpcTimeoutException(command, effectiveTimeout);
        }

        if (!string.Equals(response.Id, id, StringComparison.Ordinal) && response.Ok)
        {
            throw new InvalidDataException("IPC response id mismatch.");
        }

        if (response.ProtocolVersion != Ipc.ProtocolVersion)
        {
            throw new InvalidDataException("IPC protocol version mismatch.");
        }

        return response;
    }

    public static JsonElement Json(object? value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.Clone();
    }

    public static JsonElement StringPayload(string value) => Json(value);

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
