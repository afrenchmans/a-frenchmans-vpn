using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.Stage6.Tests;

public sealed class ServerItemViewModelTests
{
    [Fact]
    public void FromSummaryExposesPersistedMetricsAndClearsStaleErrorForNewerCheck()
    {
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var previous = ServerItemViewModel.FromSummary(CreateSummary(t0, success: false, error: "old failure"));
        previous.ApplyCheck(new CheckResult
        {
            ServerId = "a",
            CheckedAt = t0,
            Success = false,
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "old failure",
        });

        var newer = ServerItemViewModel.FromSummary(CreateSummary(t0.AddMinutes(5), success: true), previous);

        Assert.Equal(45, newer.LatencyMs);
        Assert.Equal(25_000, newer.DownloadKbps);
        Assert.Equal(8_000, newer.UploadKbps);
        Assert.Equal(14, newer.JitterMs);
        Assert.Null(newer.LastError);
        Assert.True(newer.IsWorking);
        Assert.False(newer.IsFailed);
        Assert.Contains("±14 ms", newer.PingText, StringComparison.Ordinal);
        Assert.Equal('↓', newer.SpeedText[0]);
    }

    [Fact]
    public void ApplyCheckFailureClearsMetricsAndNeverShowsPing()
    {
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var item = ServerItemViewModel.FromSummary(CreateSummary(t0, success: true));
        var checkedAt = t0.AddMinutes(5);

        item.ApplyCheck(new CheckResult
        {
            ServerId = "a",
            CheckedAt = checkedAt,
            Success = false,
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "timed out",
            LatencyMs = 250,
            JitterMs = 40.5,
            DownloadKbps = 1200,
            UploadKbps = 300,
        });

        Assert.Equal(checkedAt, item.LastCheckedAt);
        Assert.True(item.IsFailed);
        Assert.False(item.IsWorking);
        Assert.Equal("timed out", item.LastError);
        Assert.Null(item.LatencyMs);
        Assert.Null(item.JitterMs);
        Assert.Null(item.DownloadKbps);
        Assert.Null(item.UploadKbps);
        Assert.Equal("—", item.PingText);
        Assert.Equal("—", item.SpeedText);
        var loc = LocalizationService.Instance;
        Assert.Contains(loc.T("RiskCheckFailed"), item.RiskBadges);
        Assert.DoesNotContain(loc.T("RiskSlow"), item.RiskBadges);
        Assert.DoesNotContain(loc.T("RiskUnstable"), item.RiskBadges);
        var history = Assert.Single(item.History);
        Assert.Null(history.LatencyMs);
        Assert.Null(history.JitterMs);
    }

    [Fact]
    public void FailedSummaryWithLegacyMetricsIsDisplayedWithoutPing()
    {
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var failed = CreateSummary(t0.AddMinutes(5), success: false, error: "timed out") with
        {
            LatencyMs = 320,
            JitterMs = 180,
            DownloadKbps = 25_000,
            UploadKbps = 8_000,
        };

        var item = ServerItemViewModel.FromSummary(failed);

        Assert.True(item.IsFailed);
        Assert.False(item.IsWorking);
        Assert.Null(item.LatencyMs);
        Assert.Null(item.JitterMs);
        Assert.Null(item.DownloadKbps);
        Assert.Null(item.UploadKbps);
        Assert.Equal("—", item.PingText);
        Assert.Equal("—", item.SpeedText);
        var loc = LocalizationService.Instance;
        Assert.Contains(loc.T("RiskCheckFailed"), item.RiskBadges);
        Assert.DoesNotContain(loc.T("RiskSlow"), item.RiskBadges);
        Assert.DoesNotContain(loc.T("RiskUnstable"), item.RiskBadges);
    }

    [Fact]
    public void NewerFailedSummaryClearsMetricsFromPreviousSuccessfulItem()
    {
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var previous = ServerItemViewModel.FromSummary(CreateSummary(t0, success: true));
        Assert.Equal("45 ms ±14 ms", previous.PingText);

        var refreshed = ServerItemViewModel.FromSummary(
            CreateSummary(t0.AddMinutes(5), success: false, error: "timed out") with
            {
                LatencyMs = 45,
                JitterMs = 14,
                DownloadKbps = 25_000,
                UploadKbps = 8_000,
            },
            previous);

        Assert.True(refreshed.IsFailed);
        Assert.Null(refreshed.LatencyMs);
        Assert.Null(refreshed.DownloadKbps);
        Assert.Null(refreshed.UploadKbps);
        Assert.Null(refreshed.JitterMs);
        Assert.Equal("—", refreshed.PingText);
        Assert.Equal("—", refreshed.SpeedText);
    }

    [Fact]
    public void OlderSuccessfulSummaryDoesNotResurrectPingAfterFailedInMemoryCheck()
    {
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var previous = ServerItemViewModel.FromSummary(CreateSummary(t0, success: true));
        previous.ApplyCheck(new CheckResult
        {
            ServerId = "a",
            CheckedAt = t0.AddMinutes(5),
            Success = false,
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "timed out",
        });

        var refreshed = ServerItemViewModel.FromSummary(CreateSummary(t0, success: true), previous);

        Assert.True(refreshed.IsFailed);
        Assert.Null(refreshed.LatencyMs);
        Assert.Null(refreshed.DownloadKbps);
        Assert.Null(refreshed.JitterMs);
        Assert.Equal("—", refreshed.PingText);
        Assert.Equal(t0.AddMinutes(5), refreshed.LastCheckedAt);
        Assert.Equal("timed out", refreshed.LastError);
    }

    [Fact]
    public void SuccessfulReachabilityCheckKeepsPreviousQualityMetrics()
    {
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var previous = ServerItemViewModel.FromSummary(CreateSummary(t0, success: true));
        var checkedAt = t0.AddMinutes(30);

        previous.ApplyCheck(new CheckResult
        {
            ServerId = "a",
            CheckedAt = checkedAt,
            Success = true,
            ProxyHttp204Connected = true,
            LatencyMs = 30,
            ProbeCount = 1,
            ProbeSuccessCount = 1,
        });

        Assert.Equal(30, previous.LatencyMs);
        Assert.Equal(25_000, previous.DownloadKbps);
        Assert.Equal(8_000, previous.UploadKbps);
        Assert.Equal(14, previous.JitterMs);

        var newerSummary = CreateSummary(checkedAt.AddMinutes(30), success: true) with
        {
            LatencyMs = 28,
            DownloadKbps = null,
            UploadKbps = null,
            JitterMs = null,
        };
        var refreshed = ServerItemViewModel.FromSummary(newerSummary, previous);

        Assert.Equal(28, refreshed.LatencyMs);
        Assert.Equal(25_000, refreshed.DownloadKbps);
        Assert.Equal(8_000, refreshed.UploadKbps);
        Assert.Equal(14, refreshed.JitterMs);
    }

    [Fact]
    public void CountryAndSourceGroupsResolveFromCountryOrDisplayName()
    {
        var item = ServerItemViewModel.FromSummary(new ServerSummary
        {
            Id = "nl-1",
            Protocol = "VLess",
            Host = "nl.example.com",
            Port = 443,
            DisplayName = "🇳🇱 Amsterdam-01",
            Country = null,
            Source = null,
        });

        Assert.Equal("NL", item.CountryCode);
        Assert.Equal("🇳🇱", item.Flag);
        Assert.Equal("NL", item.CountryDisplay);
        Assert.Equal("NL", item.CountryGroup);
        Assert.Equal("—", item.SourceDisplay);
        Assert.Equal("—", item.SourceGroup);

        var withSource = ServerItemViewModel.FromSummary(new ServerSummary
        {
            Id = "de-1",
            Protocol = "VLess",
            Host = "de.example.com",
            Port = 443,
            DisplayName = "Germany-01",
            Country = "Germany",
            Source = "Public list",
        });

        Assert.Equal("DE", withSource.CountryCode);
        Assert.Equal("DE", withSource.CountryGroup);
        Assert.Equal("Public list", withSource.SourceGroup);
        Assert.Equal("DE", ServersViewModel.ResolveGroupKey(withSource, ServerGroupField.Country));
        Assert.Equal("Public list", ServersViewModel.ResolveGroupKey(withSource, ServerGroupField.Source));
        Assert.Equal(string.Empty, ServersViewModel.ResolveGroupKey(withSource, ServerGroupField.None));
    }

    [Fact]
    public void IsActiveRaisesPropertyChanged()
    {
        var item = ServerItemViewModel.FromSummary(CreateSummary(DateTimeOffset.UtcNow, success: true));
        var changed = new List<string?>();
        item.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        item.IsActive = true;

        Assert.True(item.IsActive);
        Assert.Contains(nameof(ServerItemViewModel.IsActive), changed);
    }

    [Fact]
    public void DefaultOrderPutsWorkingFirstUncheckedNextAndFailedAtTheBottom()
    {
        var t0 = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var failedFavorite = ServerItemViewModel.FromSummary(CreateSummary(t0, success: false, error: "timed out") with
        {
            Id = "failed-favorite",
            DisplayName = "A failed favorite",
            IsFavorite = true,
        });
        var failed = ServerItemViewModel.FromSummary(CreateSummary(t0, success: false, error: "timed out") with
        {
            Id = "failed",
            DisplayName = "A failed",
        });
        var uncheckedItem = ServerItemViewModel.FromSummary(new ServerSummary
        {
            Id = "unchecked",
            Protocol = "VLess",
            Host = "u.example.com",
            Port = 443,
            DisplayName = "A unchecked",
        });
        var slowWorking = ServerItemViewModel.FromSummary(CreateSummary(t0, success: true) with
        {
            Id = "slow-working",
            DisplayName = "A slow working",
            LatencyMs = 300,
        });
        var fastWorking = ServerItemViewModel.FromSummary(CreateSummary(t0, success: true) with
        {
            Id = "fast-working",
            DisplayName = "Z fast working",
            LatencyMs = 40,
        });

        var ordered = ServerItemViewModel.OrderForDisplay(
            [failedFavorite, uncheckedItem, failed, slowWorking, fastWorking]).ToList();

        Assert.Equal(
            ["fast-working", "slow-working", "unchecked", "failed-favorite", "failed"],
            ordered.Select(static item => item.Id));
        Assert.Equal(0, ServerItemViewModel.DisplayTier(fastWorking));
        Assert.Equal(1, ServerItemViewModel.DisplayTier(uncheckedItem));
        Assert.Equal(2, ServerItemViewModel.DisplayTier(failed));
    }

    private static ServerSummary CreateSummary(DateTimeOffset checkedAt, bool success, string? error = null) => new()
    {
        Id = "a",
        Protocol = "VLess",
        Host = "a.example.com",
        Port = 443,
        DisplayName = "A",
        LatencyMs = success ? 45 : null,
        DownloadKbps = success ? 25_000 : null,
        UploadKbps = success ? 8_000 : null,
        JitterMs = success ? 14 : null,
        LastCheckedAt = checkedAt,
        LastSuccessAt = success ? checkedAt : checkedAt.AddMinutes(-1),
        LastError = error,
    };
}
