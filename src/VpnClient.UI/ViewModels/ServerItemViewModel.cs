using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.UI.Services;

namespace VpnClient.UI.ViewModels;

public sealed class ServerItemViewModel : ObservableObject
{
    private bool _isFavorite;
    private bool _isActive;
    private int? _latencyMs;
    private DateTimeOffset? _lastCheckedAt;
    private DateTimeOffset? _lastSuccessAt;
    private string? _lastError;
    private double? _downloadKbps;
    private double? _uploadKbps;
    private double? _jitterMs;

    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public required string Protocol { get; init; }

    public required string Host { get; init; }

    public required int Port { get; init; }

    public string? Country { get; init; }

    public string? Source { get; init; }

    public bool IsEnabled { get; init; } = true;

    public ObservableCollection<CheckResult> History { get; } = [];

    public bool IsFavorite
    {
        get => _isFavorite;
        set => SetProperty(ref _isFavorite, value);
    }

    /// <summary>Сервер выбран активным для подключения.</summary>
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public int? LatencyMs
    {
        get => _latencyMs;
        private set => SetProperty(ref _latencyMs, value);
    }

    public DateTimeOffset? LastCheckedAt
    {
        get => _lastCheckedAt;
        private set => SetProperty(ref _lastCheckedAt, value);
    }

    public DateTimeOffset? LastSuccessAt
    {
        get => _lastSuccessAt;
        private set => SetProperty(ref _lastSuccessAt, value);
    }

    public string? LastError
    {
        get => _lastError;
        private set => SetProperty(ref _lastError, value);
    }

    public double? DownloadKbps
    {
        get => _downloadKbps;
        private set => SetProperty(ref _downloadKbps, value);
    }

    public double? UploadKbps
    {
        get => _uploadKbps;
        private set => SetProperty(ref _uploadKbps, value);
    }

    public double? JitterMs
    {
        get => _jitterMs;
        private set => SetProperty(ref _jitterMs, value);
    }

    public string CountryCode => CountryFlags.ResolveCountryCode(Country, DisplayName);

    public string Flag => CountryFlags.GetFlag(CountryCode.Length == 2 ? CountryCode : Country);

    public string CountryDisplay => CountryFlags.GetDisplayText(Country, DisplayName);

    public string CountryGroup => CountryDisplay;

    public string SourceDisplay => string.IsNullOrWhiteSpace(Source) ? "—" : Source!;

    public string SourceGroup => string.IsNullOrWhiteSpace(Source) ? "—" : Source!;

    public string Endpoint => Port > 0 ? $"{Host}:{Port}" : Host;

    public bool HasHistory => History.Count > 0;

    public bool IsWorking => LastCheckedAt is not null
        && LastSuccessAt is not null
        && LastSuccessAt.Value >= LastCheckedAt.Value;

    public bool IsFailed => LastCheckedAt is not null && !IsWorking;

    public string WorkingText
    {
        get
        {
            if (LastCheckedAt is null)
            {
                return Services.LocalizationService.Instance.T("RiskNoChecks");
            }

            return IsWorking
                ? Services.LocalizationService.Instance.T("Working")
                : Services.LocalizationService.Instance.T("RiskCheckFailed");
        }
    }

    /// <summary>
    /// Sort tier for the default list order: working servers first, never-checked servers next
    /// and servers whose latest check failed at the very bottom of the list.
    /// </summary>
    public static int DisplayTier(ServerItemViewModel server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.IsWorking ? 0 : server.IsFailed ? 2 : 1;
    }

    public static IOrderedEnumerable<ServerItemViewModel> OrderForDisplay(IEnumerable<ServerItemViewModel> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);
        return servers
            .OrderBy(DisplayTier)
            .ThenByDescending(static server => server.IsFavorite)
            .ThenBy(static server => server.LatencyMs ?? int.MaxValue)
            .ThenBy(static server => server.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static server => server.Id, StringComparer.Ordinal);
    }

    public string PingText => !IsWorking || LatencyMs is null
        ? "—"
        : JitterMs is null
            ? $"{LatencyMs} ms"
            : $"{LatencyMs} ms ±{JitterMs:0.#} ms";

    public string SpeedText
    {
        get
        {
            if (!IsWorking || (DownloadKbps is null && UploadKbps is null))
            {
                return "—";
            }

            return $"↓ {Formatting.FormatKbps(DownloadKbps)}  ↑ {Formatting.FormatKbps(UploadKbps)}";
        }
    }

    public string ChecksText
    {
        get
        {
            if (History.Count == 0 && LastCheckedAt is null)
            {
                return "—";
            }

            var total = Math.Max(History.Count, 1);
            var ok = History.Count > 0
                ? History.Count(static result => result.Success)
                : IsWorking ? 1 : 0;
            return $"{ok}/{total}; {LastCheckedAt?.ToLocalTime():g}";
        }
    }

    public string RiskBadgesText
    {
        get
        {
            var badges = RiskBadges;
            return badges.Count == 0 ? "—" : string.Join("; ", badges);
        }
    }

    public IReadOnlyList<string> RiskBadges
    {
        get
        {
            var loc = Services.LocalizationService.Instance;
            var badges = new List<string>();
            if (LastCheckedAt is null)
            {
                badges.Add(loc.T("RiskNoChecks"));
            }
            else if (IsFailed)
            {
                badges.Add(loc.T("RiskCheckFailed"));
            }

            if (IsWorking)
            {
                if (LatencyMs is > 300)
                {
                    badges.Add(loc.T("RiskSlow"));
                }

                if (JitterMs is > 150)
                {
                    badges.Add(loc.T("RiskUnstable"));
                }
            }

            if (string.IsNullOrWhiteSpace(Source))
            {
                badges.Add(loc.T("RiskUnknownSource"));
            }
            else if (Source.Contains("public", StringComparison.OrdinalIgnoreCase)
                     || Source.Contains("публич", StringComparison.OrdinalIgnoreCase)
                     || Source.Contains("free", StringComparison.OrdinalIgnoreCase))
            {
                badges.Add(loc.T("RiskPublicServer"));
            }

            if (string.Equals(Protocol, "VLess", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Protocol, "VMess", StringComparison.OrdinalIgnoreCase))
            {
                // UI-честность: TLS/ECH/Reality не передаются в ServerSummary; не выдаём предположение за факт.
                // Отображаем только проверяемые бейджи.
            }

            return badges;
        }
    }

    public static ServerItemViewModel FromSummary(ServerSummary summary, ServerItemViewModel? previous = null)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var item = new ServerItemViewModel
        {
            Id = summary.Id,
            DisplayName = string.IsNullOrWhiteSpace(summary.DisplayName) ? summary.Host : summary.DisplayName,
            Protocol = summary.Protocol,
            Host = summary.Host,
            Port = summary.Port,
            Country = summary.Country,
            Source = summary.Source,
            IsEnabled = summary.IsEnabled,
            IsFavorite = summary.IsFavorite,
        };
        var summaryCheckedAt = summary.LastCheckedAt;
        var previousCheckedAt = previous?._lastCheckedAt;
        var previousIsNewer = previous is not null
            && previousCheckedAt is not null
            && (summaryCheckedAt is null || previousCheckedAt > summaryCheckedAt);
        var summaryIsNewer = !previousIsNewer
            && summaryCheckedAt is not null
            && (previousCheckedAt is null || summaryCheckedAt > previousCheckedAt);

        if (previousIsNewer)
        {
            // The in-memory item already has a newer check result than this summary.
            item._latencyMs = previous!._latencyMs;
            item._lastCheckedAt = previous!._lastCheckedAt;
            item._lastSuccessAt = previous!._lastSuccessAt;
            item._lastError = previous!._lastError;
            item._downloadKbps = previous!._downloadKbps;
            item._uploadKbps = previous!._uploadKbps;
            item._jitterMs = previous!._jitterMs;
        }
        else if (summaryIsNewer)
        {
            var summarySucceeded = summary.LastSuccessAt is not null
                && summary.LastSuccessAt.Value >= summaryCheckedAt!.Value;
            item._lastCheckedAt = summaryCheckedAt;
            item._lastSuccessAt = summary.LastSuccessAt;
            item._lastError = summary.LastError;
            if (summarySucceeded)
            {
                // A successful L1 reachability check does not measure speed/jitter, so keep the last
                // L2 quality values instead of blanking the columns after every background cycle.
                item._latencyMs = summary.LatencyMs;
                item._downloadKbps = summary.DownloadKbps ?? previous?._downloadKbps;
                item._uploadKbps = summary.UploadKbps ?? previous?._uploadKbps;
                item._jitterMs = summary.JitterMs ?? previous?._jitterMs;
            }
        }
        else
        {
            // Same check timestamp (or no check timestamps): merge, preferring summary values.
            var previousWorking = previous?.IsWorking == true;
            item._latencyMs = summary.LatencyMs ?? (previousWorking ? previous!._latencyMs : null);
            item._lastCheckedAt = summaryCheckedAt ?? previous?._lastCheckedAt;
            item._lastSuccessAt = summary.LastSuccessAt ?? previous?._lastSuccessAt;
            item._lastError = summary.LastError ?? previous?._lastError;
            item._downloadKbps = summary.DownloadKbps ?? (previousWorking ? previous!._downloadKbps : null);
            item._uploadKbps = summary.UploadKbps ?? (previousWorking ? previous!._uploadKbps : null);
            item._jitterMs = summary.JitterMs ?? (previousWorking ? previous!._jitterMs : null);
        }

        // Defensive: never expose quality metrics for a state whose latest check did not succeed
        // (covers legacy summaries and inconsistent persisted rows).
        if (!item.IsWorking)
        {
            item._latencyMs = null;
            item._downloadKbps = null;
            item._uploadKbps = null;
            item._jitterMs = null;
        }

        if (previous is not null)
        {
            foreach (var result in previous.History.TakeLast(50))
            {
                item.History.Add(result);
            }
        }

        return item;
    }

    public void ApplyCheck(CheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var normalized = result.WithoutMetricsOnFailure();
        LatencyMs = normalized.LatencyMs;
        LastCheckedAt = normalized.CheckedAt;
        if (normalized.Success)
        {
            LastSuccessAt = normalized.CheckedAt;
        }

        LastError = normalized.ErrorSanitized;
        // L1 reachability checks do not measure speed or jitter; keep the previous L2
        // measurements on success, but clear everything when the check failed.
        if (!normalized.Success)
        {
            DownloadKbps = null;
            UploadKbps = null;
            JitterMs = null;
        }
        else
        {
            if (normalized.DownloadKbps is not null)
            {
                DownloadKbps = normalized.DownloadKbps;
            }

            if (normalized.UploadKbps is not null)
            {
                UploadKbps = normalized.UploadKbps;
            }

            if (normalized.JitterMs is not null)
            {
                JitterMs = normalized.JitterMs;
            }
        }

        History.Add(normalized);
        while (History.Count > 50)
        {
            History.RemoveAt(0);
        }

        RaiseDerivedChanged();
    }

    public void RaiseDerivedChanged()
    {
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(WorkingText));
        OnPropertyChanged(nameof(PingText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(ChecksText));
        OnPropertyChanged(nameof(RiskBadges));
        OnPropertyChanged(nameof(RiskBadgesText));
        OnPropertyChanged(nameof(HasHistory));
    }
}
