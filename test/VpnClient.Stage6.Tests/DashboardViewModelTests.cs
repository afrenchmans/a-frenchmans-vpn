using System.Reflection;
using VpnClient.Contracts;
using VpnClient.Core.Models;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.Stage6.Tests;

public sealed class DashboardViewModelTests
{
    [Fact]
    public void RecordSpeedSampleRequiresConnectedStateThrottlesAndTrimsToSixtySeconds()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = CreateSettings(directory);
            var servers = new ServersViewModel(new IpcService(), new QrCodeService());
            var dashboard = CreateDashboard(settings, servers);
            var t0 = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

            dashboard.ApplyStatus(new ConnectionStatus
            {
                State = TunnelState.Connected,
                Mode = VpnConnectionMode.Tunnel,
                ServerName = "NL",
                ConnectedAt = t0,
            });
            dashboard.ClearSpeedSamples();
            Assert.True(dashboard.NoSpeedSamples);
            Assert.False(dashboard.HasSpeedSamples);

            dashboard.RecordSpeedSample(t0, 100, 20);
            Assert.Single(dashboard.SpeedSamples);
            Assert.True(dashboard.HasSpeedSamples);
            Assert.False(dashboard.NoSpeedSamples);

            dashboard.RecordSpeedSample(t0.AddMilliseconds(500), 999, 999);
            Assert.Single(dashboard.SpeedSamples);

            dashboard.RecordSpeedSample(t0.AddSeconds(10), 200, 30);
            dashboard.RecordSpeedSample(t0.AddSeconds(20), 300, 40);
            Assert.Equal(3, dashboard.SpeedSamples.Count);

            dashboard.RecordSpeedSample(t0.AddSeconds(71), 400, 50);
            Assert.Equal(2, dashboard.SpeedSamples.Count);
            Assert.Equal(t0.AddSeconds(20), dashboard.SpeedSamples[0].Timestamp);
            Assert.Equal(t0.AddSeconds(71), dashboard.SpeedSamples[^1].Timestamp);
            Assert.Equal(400, dashboard.SpeedSamples[^1].DownloadKbps);

            dashboard.ClearSpeedSamples();
            Assert.Empty(dashboard.SpeedSamples);
            Assert.True(dashboard.NoSpeedSamples);

            dashboard.ApplyStatus(new ConnectionStatus { State = TunnelState.Disconnected });
            dashboard.RecordSpeedSample(t0.AddSeconds(80), 500, 60);
            Assert.Empty(dashboard.SpeedSamples);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ApplyStatusHidesPingUnlessConnected()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = CreateSettings(directory);
            var servers = new ServersViewModel(new IpcService(), new QrCodeService());
            var dashboard = CreateDashboard(settings, servers);

            dashboard.ApplyStatus(new ConnectionStatus
            {
                State = TunnelState.Connected,
                Mode = VpnConnectionMode.Tunnel,
                ServerName = "NL",
                PingMs = 48,
                ConnectedAt = DateTimeOffset.UtcNow,
            });
            Assert.Equal(48, dashboard.PingMs);
            Assert.Equal("48 ms", dashboard.PingText);

            dashboard.ApplyStatus(new ConnectionStatus
            {
                State = TunnelState.Failed,
                Mode = VpnConnectionMode.Tunnel,
                ServerName = "NL",
                PingMs = 48,
                ErrorCode = "VerificationFailed",
                ErrorMessage = "real request failed",
            });
            Assert.Null(dashboard.PingMs);
            Assert.Equal("—", dashboard.PingText);

            dashboard.ApplyStatus(new ConnectionStatus
            {
                State = TunnelState.Connected,
                Mode = VpnConnectionMode.Tunnel,
                ServerName = "NL",
                PingMs = 30,
                ConnectedAt = DateTimeOffset.UtcNow,
            });
            dashboard.ApplyStatus(new ConnectionStatus
            {
                State = TunnelState.Disconnected,
                Mode = VpnConnectionMode.Tunnel,
                PingMs = 30,
            });
            Assert.Null(dashboard.PingMs);
            Assert.Equal("—", dashboard.PingText);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void EnsureActiveServerLimitsQuickListAndKeepsSelectedServer()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = CreateSettings(directory);
            var servers = new ServersViewModel(new IpcService(), new QrCodeService());
            for (var index = 0; index < 130; index++)
            {
                var id = $"s{index:000}";
                servers.Servers.Add(ServerItemViewModel.FromSummary(new ServerSummary
                {
                    Id = id,
                    Protocol = nameof(ServerProtocol.VLess),
                    Host = id + ".example.com",
                    Port = 443,
                    DisplayName = $"S{index:000}",
                }));
            }

            var dashboard = CreateDashboard(settings, servers);
            var selected = servers.Servers[^1];
            var browsed = servers.Servers[0];
            dashboard.SelectedServerId = selected.Id;
            servers.SelectedServer = browsed;

            var ensureActiveServer = typeof(DashboardViewModel)
                .GetMethod("EnsureActiveServer", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("EnsureActiveServer missing.");
            ensureActiveServer.Invoke(dashboard, []);

            Assert.Equal(DashboardViewModel.QuickServerLimit + 1, dashboard.AvailableServers.Count);
            Assert.Same(selected, dashboard.AvailableServers[0]);
            Assert.Same(selected, dashboard.SelectedServer);
            Assert.Equal(selected.Id, dashboard.SelectedServerId);
            Assert.Equal(selected.Id, servers.ActiveServerId);
            Assert.True(selected.IsActive);
            Assert.False(browsed.IsActive);
            Assert.Same(browsed, servers.SelectedServer);
            Assert.Equal(DashboardViewModel.QuickServerLimit, dashboard.AvailableServers.Count(server => server.Id != selected.Id));
            Assert.Equal(
                dashboard.AvailableServers.Count,
                dashboard.AvailableServers.Select(static server => server.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.DoesNotContain(dashboard.AvailableServers, static server => server.Id == "s100");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyStatusSyncsActiveServerWithoutReplacingBrowsedListSelection()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = CreateSettings(directory);
            var servers = new ServersViewModel(new IpcService(), new QrCodeService());
            var browsed = ServerItemViewModel.FromSummary(new ServerSummary
            {
                Id = "browsed",
                Protocol = nameof(ServerProtocol.VLess),
                Host = "browsed.example.com",
                Port = 443,
                DisplayName = "Browsed",
            });
            var active = ServerItemViewModel.FromSummary(new ServerSummary
            {
                Id = "active",
                Protocol = nameof(ServerProtocol.VLess),
                Host = "active.example.com",
                Port = 443,
                DisplayName = "Active",
            });
            servers.Servers.Add(browsed);
            servers.Servers.Add(active);
            servers.SelectedServer = browsed;
            var dashboard = CreateDashboard(settings, servers);

            dashboard.ApplyStatus(new ConnectionStatus
            {
                State = TunnelState.Connected,
                Mode = VpnConnectionMode.Tunnel,
                ServerId = active.Id,
                ServerName = active.DisplayName,
                PingMs = 30,
                ConnectedAt = DateTimeOffset.UtcNow,
            });

            Assert.Equal(active.Id, dashboard.SelectedServerId);
            Assert.Same(active, dashboard.SelectedServer);
            Assert.Equal(active.Id, servers.ActiveServerId);
            Assert.True(active.IsActive);
            Assert.False(browsed.IsActive);
            Assert.Same(browsed, servers.SelectedServer);
            Assert.False(servers.IsSelectedServerActive);

            var settingsPath = Path.Combine(directory, "ui-settings.json");
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!File.Exists(settingsPath) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            Assert.True(File.Exists(settingsPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ApplyExceptionShowsTimeoutSeparatelyFromCancellation()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = CreateSettings(directory);
            var servers = new ServersViewModel(new IpcService(), new QrCodeService());
            var dashboard = CreateDashboard(settings, servers);

            dashboard.ApplyException(new TimeoutException("IPC timed out"));

            Assert.Equal(LocalizationService.Instance.T("OperationTimedOut"), dashboard.StatusMessage);
            Assert.Equal(Wpf.Ui.Controls.InfoBarSeverity.Warning, dashboard.StatusSeverity);
            Assert.NotEqual("Canceled", dashboard.ErrorCode);

            dashboard.ApplyException(new OperationCanceledException());

            Assert.Equal(LocalizationService.Instance.T("OperationCanceled"), dashboard.StatusMessage);
            Assert.Equal("Canceled", dashboard.ErrorCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static DashboardViewModel CreateDashboard(SettingsService settings, ServersViewModel servers)
    {
        var ipc = new IpcService();
        var programs = new ProgramsViewModel(ipc, new AppIconService());
        var logs = new LogsViewModel(ipc);
        var tray = new TrayService(settings);
        return new DashboardViewModel(ipc, servers, programs, logs, settings, tray);
    }

    private static SettingsService CreateSettings(string directory)
    {
        var settings = new SettingsService();
        typeof(SettingsService).GetField("_settingsPath", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(settings, Path.Combine(directory, "ui-settings.json"));
        return settings;
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientStage6Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
