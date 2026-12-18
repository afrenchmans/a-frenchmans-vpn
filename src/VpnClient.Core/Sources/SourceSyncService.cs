using VpnClient.Core.Models;
using VpnClient.Core.Parsing;
using VpnClient.Core.Persistence;

namespace VpnClient.Core.Sources;

public sealed record SourceSyncResult
{
    public required int ServerCount { get; init; }

    public required int ParseErrorCount { get; init; }

    public required string? Error { get; init; }

    public bool IsSuccess => Error is null;
}

public sealed class SourceSyncService
{
    private const int MaxContentBytes = 10 * 1024 * 1024;
    private const string ManualSourceId = "manual";
    private readonly IServerRepository _repository;
    private readonly HttpClient _httpClient;
    private readonly TimeSpan _requestTimeout;

    public SourceSyncService(IServerRepository repository, HttpClient httpClient, TimeSpan? requestTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(httpClient);
        _repository = repository;
        _httpClient = httpClient;
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(30);
    }

    public async Task<ServerSource> AddSourceAsync(
        string url,
        string? name = null,
        ServerSourceType type = ServerSourceType.Auto,
        int updateIntervalMinutes = 60,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ValidateSubscriptionUrl(url);

        var source = new ServerSource
        {
            Id = ServerIdentity.CreateSourceId(url.Trim()),
            Name = string.IsNullOrWhiteSpace(name) ? InferSourceName(url) : name.Trim(),
            Url = url.Trim(),
            Type = type,
            Enabled = true,
            AutoUpdate = true,
            UpdateIntervalMinutes = Math.Max(1, updateIntervalMinutes),
            CreatedAt = DateTimeOffset.UtcNow,
            IsUserAdded = true,
        };

        await _repository.UpsertSourceAsync(source, cancellationToken).ConfigureAwait(false);
        return source;
    }

    public async Task<SourceSyncResult> RefreshSourceAsync(ServerSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var fetchAt = DateTimeOffset.UtcNow;

        try
        {
            var content = await FetchContentAsync(source.Url, cancellationToken).ConfigureAwait(false);
            var sourceName = string.IsNullOrWhiteSpace(source.Name) ? InferSourceName(source.Url) : source.Name;
            var parsed = SubscriptionParser.Parse(content, sourceName, source.Id);

            // WireGuard file content is valid input; URL sources containing share links are also valid.
            if (parsed.Servers.Count == 0)
            {
                throw new FormatException("No supported servers found.");
            }

            var seenAt = DateTimeOffset.UtcNow;
            var incoming = parsed.Servers.Select(server => server with
            {
                Source = sourceName,
                SourceId = source.Id,
                LastSeenAt = seenAt,
                Sources = [sourceName],
            }).ToList();

            await _repository.UpsertServersAsync(incoming, cancellationToken).ConfigureAwait(false);
            await _repository.UpsertSourceAsync(source with
            {
                Name = sourceName,
                LastFetchAt = fetchAt,
                LastSuccessAt = DateTimeOffset.UtcNow,
                LastError = null,
            }, cancellationToken).ConfigureAwait(false);

            return new SourceSyncResult
            {
                ServerCount = incoming.Count,
                ParseErrorCount = parsed.Errors.Count,
                Error = null,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or IOException or FormatException or UriFormatException)
        {
            var error = SafeError(ex);
            await _repository.UpsertSourceAsync(source with
            {
                LastFetchAt = fetchAt,
                LastError = error,
            }, cancellationToken).ConfigureAwait(false);

            return new SourceSyncResult { ServerCount = 0, ParseErrorCount = 0, Error = error };
        }
    }

    public async Task<int> RefreshDueSourcesAsync(CancellationToken cancellationToken = default)
    {
        var sources = await _repository.ListSourcesAsync(cancellationToken).ConfigureAwait(false);
        var refreshed = 0;
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!source.Enabled || !source.AutoUpdate || source.Id == ManualSourceId || source.Url.StartsWith("manual://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var interval = TimeSpan.FromMinutes(Math.Max(1, source.UpdateIntervalMinutes));
            if (source.LastFetchAt is not null && DateTimeOffset.UtcNow - source.LastFetchAt.Value < interval)
            {
                continue;
            }

            await RefreshSourceAsync(source, cancellationToken).ConfigureAwait(false);
            refreshed++;
        }

        return refreshed;
    }

    public async Task<IReadOnlyList<ServerConfig>> AddManualServerAsync(string serverOrWireGuardConfig, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverOrWireGuardConfig);
        await EnsureManualSourceAsync(cancellationToken).ConfigureAwait(false);

        var parsed = SubscriptionParser.Parse(serverOrWireGuardConfig, "Manual", ManualSourceId);
        if (parsed.Servers.Count == 0)
        {
            var details = parsed.Errors.FirstOrDefault()?.Message ?? "No supported server found.";
            throw new FormatException(details);
        }

        var servers = parsed.Servers.Select(server => server with
        {
            Source = "Manual",
            SourceId = ManualSourceId,
            LastSeenAt = DateTimeOffset.UtcNow,
            Sources = ["Manual"],
        }).ToList();

        await _repository.UpsertServersAsync(servers, cancellationToken).ConfigureAwait(false);
        return servers;
    }

    public async Task RemoveManualServerAsync(string serverId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        await _repository.RemoveServerAsync(serverId, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureManualSourceAsync(CancellationToken cancellationToken)
    {
        if (await _repository.GetSourceAsync(ManualSourceId, cancellationToken).ConfigureAwait(false) is not null)
        {
            return;
        }

        await _repository.UpsertSourceAsync(new ServerSource
        {
            Id = ManualSourceId,
            Name = "Manual",
            Url = "manual://local",
            Enabled = false,
            AutoUpdate = false,
            CreatedAt = DateTimeOffset.UtcNow,
            IsUserAdded = true,
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> FetchContentAsync(string url, CancellationToken cancellationToken)
    {
        ValidateSubscriptionUrl(url);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("VpnClient/1.0");
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > MaxContentBytes)
        {
            throw new FormatException("Subscription content exceeds size limit.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaxContentBytes)
            {
                throw new FormatException("Subscription content exceeds size limit.");
            }

            output.Write(buffer, 0, read);
        }

        output.Position = 0;
        using var reader = new StreamReader(output, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
    }

    private static void ValidateSubscriptionUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new UriFormatException("Only HTTP and HTTPS subscription URLs are supported.");
        }
    }

    private static string InferSourceName(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host;
        }

        return "Custom subscription";
    }

    private static string SafeError(Exception exception)
    {
        return exception switch
        {
            HttpRequestException => "Subscription HTTP request failed.",
            TaskCanceledException => "Subscription request timed out.",
            TimeoutException => "Subscription request timed out.",
            FormatException => "Subscription contains no supported valid servers or exceeds limits.",
            IOException => "Subscription read failed.",
            _ => "Subscription refresh failed.",
        };
    }
}
