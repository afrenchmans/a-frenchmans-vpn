using System.Reflection;
using VpnClient.Contracts;
using VpnClient.Core.Models;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.Stage6.Tests;

public sealed class ActiveServerSelectionTests
{
    [Fact]
    public void ActivateServerSelectsRowAndRaisesEvent()
    {
        var servers = new ServersViewModel(new IpcService(), new QrCodeService());
        var first = CreateServer("first");
        var second = CreateServer("second");
        servers.Servers.Add(first);
        servers.Servers.Add(second);
        servers.SelectedServer = first;
        ServerItemViewModel? requested = null;
        servers.ActiveServerRequested += (_, server) => requested = server;

        servers.ActivateServer(second);

        Assert.Same(second, servers.SelectedServer);
        Assert.Same(second, requested);
        Assert.Contains(second.DisplayName, servers.StatusMessage);
    }

    [Fact]
    public void DashboardKeepsActiveServerWhenListSelectionChanges()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = CreateSettings(directory);
            var servers = new ServersViewModel(new IpcService(), new QrCodeService());
            var dashboard = CreateDashboard(settings, servers);
            var first = CreateServer("first");
            var second = CreateServer("second");
            servers.Servers.Add(first);
            servers.Servers.Add(second);

            dashboard.SelectedServerId = first.Id;
            servers.SelectedServer = second;

            Assert.Equal(first.Id, dashboard.SelectedServerId);
            Assert.Equal(first.Id, settings.Current.ActiveServerId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static ServerItemViewModel CreateServer(string id) =>
        ServerItemViewModel.FromSummary(new ServerSummary
        {
            Id = id,
            Protocol = nameof(ServerProtocol.VLess),
            Host = id + ".example.com",
            Port = 443,
            DisplayName = id,
        });

    private static SettingsService CreateSettings(string directory)
    {
        var settings = new SettingsService();
        typeof(SettingsService).GetField("_settingsPath", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(settings, Path.Combine(directory, "ui-settings.json"));
        return settings;
    }

    private static DashboardViewModel CreateDashboard(SettingsService settings, ServersViewModel servers)
    {
        var ipc = new IpcService();
        var programs = new ProgramsViewModel(ipc, new AppIconService());
        var logs = new LogsViewModel(ipc);
        var tray = new TrayService(settings);
        return new DashboardViewModel(ipc, servers, programs, logs, settings, tray);
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientStage6Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
