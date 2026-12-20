using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VpnClient.Contracts;
using VpnClient.Core.Checking;

namespace VpnClient.UI.ViewModels;

public sealed class ServerItemViewModel : ObservableObject
{
    private bool _isFavorite;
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

    public static IOrderedEnumerable<ServerItemViewModel> OrderForDisplay(IEnumerable<ServerItemViewModel> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);
        return servers
            .OrderByDescending(static server => server.IsWorking)
            .ThenByDescending(static server => server.IsFavorite)
            .ThenBy(static server => server.LatencyMs ?? int.MaxValue)
            .ThenBy(static server => server.DisplayName, StringComparer.OrdinalIgnoreCase);
    }

    public string PingText => LatencyMs is null
        ? "—"
        : JitterMs is null
            ? $"{LatencyMs} ms"
            : $"{LatencyMs} ms ±{JitterMs:0.#} ms";

    public string SpeedText
    {
        get
        {
            if (DownloadKbps is null && UploadKbps is null)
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

            if (LatencyMs is > 300)
            {
                badges.Add(loc.T("RiskSlow"));
            }

            if (JitterMs is > 150)
            {
                badges.Add(loc.T("RiskUnstable"));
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
        if (previous is not null && previousCheckedAt is not null && (summaryCheckedAt is null || summaryCheckedAt < previousCheckedAt))
        {
            // The in-memory item already has a newer check result than this summary.
            item._latencyMs = previous._latencyMs ?? summary.LatencyMs;
            item._lastCheckedAt = previous._lastCheckedAt;
            item._lastSuccessAt = previous._lastSuccessAt ?? summary.LastSuccessAt;
            item._lastError = previous._lastError ?? summary.LastError;
            item._downloadKbps = previous._downloadKbps ?? summary.DownloadKbps;
            item._uploadKbps = previous._uploadKbps ?? summary.UploadKbps;
            item._jitterMs = previous._jitterMs ?? summary.JitterMs;
        }
        else if (previous is not null && summaryCheckedAt is not null && previousCheckedAt is not null && summaryCheckedAt > previousCheckedAt)
        {
            // The summary reflects a newer check, so clear metrics that are absent in the new result.
            // A successful L1 reachability check does not measure speed/jitter, so keep the last
            // L2 quality values instead of blanking the columns after every background cycle.
            var latestSucceeded = summary.LastSuccessAt == summaryCheckedAt;
            item._latencyMs = summary.LatencyMs;
            item._lastCheckedAt = summaryCheckedAt;
            item._lastSuccessAt = summary.LastSuccessAt;
            item._lastError = summary.LastError;
            item._downloadKbps = summary.DownloadKbps ?? (latestSucceeded ? previous._downloadKbps : null);
            item._uploadKbps = summary.UploadKbps ?? (latestSucceeded ? previous._uploadKbps : null);
            item._jitterMs = summary.JitterMs ?? (latestSucceeded ? previous._jitterMs : null);
        }
        else
        {
            item._latencyMs = summary.LatencyMs ?? previous?._latencyMs;
            item._lastCheckedAt = summaryCheckedAt ?? previous?._lastCheckedAt;
            item._lastSuccessAt = summary.LastSuccessAt ?? previous?._lastSuccessAt;
            item._lastError = summary.LastError ?? previous?._lastError;
            item._downloadKbps = summary.DownloadKbps ?? previous?._downloadKbps;
            item._uploadKbps = summary.UploadKbps ?? previous?._uploadKbps;
            item._jitterMs = summary.JitterMs ?? previous?._jitterMs;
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
        LatencyMs = result.LatencyMs;
        LastCheckedAt = result.CheckedAt;
        if (result.Success)
        {
            LastSuccessAt = result.CheckedAt;
        }

        LastError = result.ErrorSanitized;
        // L1 reachability checks do not measure speed or jitter; keep the previous L2
        // measurements on success, but clear everything when the check failed.
        if (!result.Success || result.DownloadKbps is not null)
        {
            DownloadKbps = result.DownloadKbps;
        }

        if (!result.Success || result.UploadKbps is not null)
        {
            UploadKbps = result.UploadKbps;
        }

        if (!result.Success || result.JitterMs is not null)
        {
            JitterMs = result.JitterMs;
        }

        History.Add(result);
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
    }
}
