using System.Text.Json;
using System.Text.Json.Serialization;
using VpnClient.Contracts;

namespace VpnClient.UI.Services;

public sealed class IpcException : Exception
{
    public IpcException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? nameof(TunnelFailureKind.Internal) : errorCode;
    }

    public string ErrorCode { get; }
}

/// <summary>
/// Тонкая async-обёртка над VpnClient.Contracts.IpcClient. Без блокирующих вызовов;
/// все команды принимают CancellationToken. Секреты не логируются и не попадают в сообщения об ошибках.
/// </summary>
public sealed class IpcService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    private readonly IpcClient _client;
    private bool _disposed;

    public IpcService(IpcClient? client = null)
    {
        _client = client ?? new IpcClient(Ipc.PipeName);
    }

    public static JsonSerializerOptions SerializerOptions => JsonOptions;

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068:CancellationToken parameters must come last", Justification = "Optional timeout keeps existing cancellationToken call sites source-compatible.")]
    public async Task<IpcResponse> SendRawAsync(
        string command,
        JsonElement payload = default,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var response = await _client.SendAsync(command, payload, timeout, cancellationToken).ConfigureAwait(false);
        if (!response.Ok)
        {
            var message = Sanitize(response.ErrorMessage) ?? LocalizationService.Instance.T("OperationFailed");
            throw new IpcException(response.ErrorCode ?? nameof(TunnelFailureKind.Internal), message);
        }

        return response;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068:CancellationToken parameters must come last", Justification = "Optional timeout keeps existing cancellationToken call sites source-compatible.")]
    public async Task SendAsync(
        string command,
        object? payload = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        var json = payload is null ? EmptyObject() : ToJson(payload);
        await SendRawAsync(command, json, cancellationToken, timeout).ConfigureAwait(false);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068:CancellationToken parameters must come last", Justification = "Optional timeout keeps existing cancellationToken call sites source-compatible.")]
    public async Task<T?> SendAsync<T>(
        string command,
        object? payload = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        var json = payload is null ? EmptyObject() : ToJson(payload);
        var response = await SendRawAsync(command, json, cancellationToken, timeout).ConfigureAwait(false);
        if (response.Payload is null || response.Payload.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        return response.Payload.Value.Deserialize<T>(JsonOptions);
    }

    public static JsonElement ToJson(object? value)
    {
        if (value is JsonElement element)
        {
            return element.ValueKind == JsonValueKind.Undefined ? EmptyObject() : element;
        }

        return IpcClient.Json(value);
    }

    // Удобные типизированные команды Stage 1–4.
    public Task<ConnectionStatus?> GetStatusAsync(CancellationToken cancellationToken = default) =>
        SendAsync<ConnectionStatus>(IpcCommands.GetStatus, cancellationToken: cancellationToken);

    public Task<List<ServerSummary>?> ListServersAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<ServerSummary>>(IpcCommands.ListServers, cancellationToken: cancellationToken, timeout: Ipc.ServerListTimeout);

    public Task<List<SourceSummary>?> ListSourcesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<SourceSummary>>(IpcCommands.ListSources, cancellationToken: cancellationToken);

    public Task<List<string>?> GetLogsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<string>>(IpcCommands.GetLogs, cancellationToken: cancellationToken);

    public static string? Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        return VpnClient.Core.Security.SensitiveDataSanitizer.Sanitize(value);
    }

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
