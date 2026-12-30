using VpnClient.Contracts;
using VpnClient.Core.SplitTunneling;

namespace VpnClient.Service.Connection;

/// <summary>
/// Handles the additive SetServiceRouting IPC command: an empty request reads persisted state,
/// partial requests preserve omitted categories and apply the merge atomically.
/// </summary>
public sealed class ServiceRoutingCommandHandler : IDisposable
{
    private readonly ISplitTunnelRepository _repository;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ServiceRoutingCommandHandler(ISplitTunnelRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public async Task<ServiceRoutingState> ApplyAsync(
        ServiceRoutingRequest request,
        Func<CancellationToken, Task<SplitTunnelUpdateResult>> reloadAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reloadAsync);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _repository.InitializeAsync(cancellationToken).ConfigureAwait(false);
            var current = await _repository.GetServiceRoutingAsync(cancellationToken).ConfigureAwait(false);
            if (request.Ai is null && request.YouTube is null && request.Telegram is null)
            {
                return ToState(current, update: null);
            }

            var next = current with
            {
                Ai = ResolveMode(request.Ai, current.Ai, "AI"),
                YouTube = ResolveMode(request.YouTube, current.YouTube, "YouTube"),
                Telegram = ResolveMode(request.Telegram, current.Telegram, "Telegram"),
            };
            await _repository.SetServiceRoutingAsync(next, cancellationToken).ConfigureAwait(false);
            var update = await reloadAsync(cancellationToken).ConfigureAwait(false);
            return ToState(next, update);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private static ServiceRoutingMode ResolveMode(ServiceRoutingMode? requested, ServiceRoutingMode fallback, string name)
    {
        if (!requested.HasValue)
        {
            return fallback;
        }

        if (!Enum.IsDefined(requested.Value))
        {
            throw new FormatException($"Unknown {name} service routing mode.");
        }

        return requested.Value;
    }

    private static ServiceRoutingState ToState(ServiceRoutingOptions options, SplitTunnelUpdateResult? update) => new()
    {
        Ai = options.Ai,
        YouTube = options.YouTube,
        Telegram = options.Telegram,
        Update = update,
    };
}
