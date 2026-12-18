using VpnClient.Core.Models;
using VpnClient.Core.Persistence;

namespace VpnClient.Core.Sources;

/// <summary>
/// Adds the built-in free public sources once per installation. The marker file records which
/// built-in IDs were already offered, so sources removed by the user stay removed while newly
/// added catalog entries are still seeded on upgrade.
/// </summary>
public sealed class DefaultSourceSeeder
{
    private const string MarkerHeader = "v2";
    private readonly IServerRepository _repository;
    private readonly IReadOnlyList<DefaultSourceDefinition> _defaults;
    private readonly string? _markerPath;

    public DefaultSourceSeeder(
        IServerRepository repository,
        IReadOnlyList<DefaultSourceDefinition>? defaults = null,
        string? markerPath = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
        _defaults = defaults ?? DefaultSourceCatalog.FreePublicSources;
        _markerPath = string.IsNullOrWhiteSpace(markerPath) ? null : markerPath;
    }

    public async Task<int> SeedAsync(CancellationToken cancellationToken = default)
    {
        var seededIds = ReadSeededIds();
        var added = 0;
        foreach (var definition in _defaults)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (seededIds.Contains(definition.Id))
            {
                continue;
            }

            if (await _repository.GetSourceAsync(definition.Id, cancellationToken).ConfigureAwait(false) is null)
            {
                await _repository.UpsertSourceAsync(new ServerSource
                {
                    Id = definition.Id,
                    Name = definition.Name,
                    Url = definition.Url,
                    Type = ServerSourceType.Auto,
                    Enabled = true,
                    AutoUpdate = true,
                    UpdateIntervalMinutes = Math.Max(1, definition.UpdateIntervalMinutes),
                    CreatedAt = DateTimeOffset.UtcNow,
                    IsUserAdded = false,
                }, cancellationToken).ConfigureAwait(false);
                added++;
            }

            seededIds.Add(definition.Id);
        }

        WriteMarker(seededIds);
        return added;
    }

    private HashSet<string> ReadSeededIds()
    {
        var seeded = new HashSet<string>(StringComparer.Ordinal);
        if (_markerPath is null || !File.Exists(_markerPath))
        {
            return seeded;
        }

        var lines = File.ReadAllLines(_markerPath)
            .Select(static line => line.Trim())
            .Where(static line => line.Length > 0)
            .ToList();
        if (lines.Count > 0 && string.Equals(lines[0], MarkerHeader, StringComparison.Ordinal))
        {
            foreach (var id in lines.Skip(1))
            {
                seeded.Add(id);
            }

            return seeded;
        }

        // Legacy marker files only contained a timestamp. Treat the original built-ins as already
        // offered so deleted ones are not resurrected; new catalog entries are still seeded.
        foreach (var id in DefaultSourceCatalog.LegacyFreePublicSourceIds)
        {
            seeded.Add(id);
        }

        return seeded;
    }

    private void WriteMarker(HashSet<string> seededIds)
    {
        if (_markerPath is null)
        {
            return;
        }

        var directory = Path.GetDirectoryName(_markerPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var ordered = new List<string>();
        foreach (var definition in _defaults)
        {
            if (seededIds.Remove(definition.Id))
            {
                ordered.Add(definition.Id);
            }
        }

        ordered.AddRange(seededIds.OrderBy(static id => id, StringComparer.Ordinal));
        File.WriteAllLines(_markerPath, new[] { MarkerHeader }.Concat(ordered));
    }
}
