using System.Text.Json;
using VpnClient.Contracts;
using VpnClient.UI.Services;

namespace VpnClient.Stage6.Tests;

internal sealed class FakeIpcService : IIpcService
{
    private readonly object _sync = new();
    private readonly List<(string Command, JsonElement Payload)> _requests = [];

    public Func<string, JsonElement, object?>? Responder { get; set; }

    public IReadOnlyList<(string Command, JsonElement Payload)> Requests
    {
        get
        {
            lock (_sync)
            {
                return [.. _requests];
            }
        }
    }

    public void ClearRequests()
    {
        lock (_sync)
        {
            _requests.Clear();
        }
    }

    public Task<IpcResponse> SendRawAsync(
        string command,
        JsonElement payload = default,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var element = NormalizePayload(payload);
        Record(command, element);
        if (Responder?.Invoke(command, element) is Exception ex)
        {
            return Task.FromException<IpcResponse>(ex);
        }

        return Task.FromResult(IpcResponse.Success(Guid.NewGuid().ToString("N"), EmptyObject()));
    }

    public Task SendAsync(
        string command,
        object? payload = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var element = payload is null ? EmptyObject() : IpcService.ToJson(payload);
        Record(command, element);
        return Responder?.Invoke(command, element) is Exception ex
            ? Task.FromException(ex)
            : Task.CompletedTask;
    }

    public Task<T?> SendAsync<T>(
        string command,
        object? payload = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var element = payload is null ? EmptyObject() : IpcService.ToJson(payload);
        Record(command, element);
        object? response;
        try
        {
            response = Responder?.Invoke(command, element);
        }
        catch (Exception ex)
        {
            return Task.FromException<T?>(ex);
        }

        if (response is Exception error)
        {
            return Task.FromException<T?>(error);
        }

        if (response is null)
        {
            return Task.FromResult(default(T?));
        }

        if (response is T typed)
        {
            return Task.FromResult<T?>(typed);
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, IpcService.SerializerOptions);
        return Task.FromResult(JsonSerializer.Deserialize<T>(bytes, IpcService.SerializerOptions));
    }

    private void Record(string command, JsonElement payload)
    {
        lock (_sync)
        {
            _requests.Add((command, payload));
        }
    }

    private static JsonElement NormalizePayload(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Undefined ? EmptyObject() : payload;

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    public void Dispose()
    {
    }
}
