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
        Assert.Equal(second.Id, servers.ActiveServerId);
        Assert.True(second.IsActive);
        Assert.False(first.IsActive);
        Assert.Contains(second.DisplayName, servers.StatusMessage);
    }

    [Fact]
    public void SelectingServerDoesNotChangeActiveServer()
    {
        var servers = new ServersViewModel(new IpcService(), new QrCodeService());
        var first = CreateServer("first");
        var second = CreateServer("second");
        servers.Servers.Add(first);
        servers.Servers.Add(second);
        servers.ActiveServerId = first.Id;

        servers.SelectedServer = second;

        Assert.Equal(first.Id, servers.ActiveServerId);
        Assert.True(first.IsActive);
        Assert.False(second.IsActive);
        Assert.False(servers.IsSelectedServerActive);

        servers.ActiveServerId = second.Id;

        Assert.False(first.IsActive);
        Assert.True(second.IsActive);
        Assert.Same(second, servers.SelectedServer);
        Assert.True(servers.IsSelectedServerActive);
    }

    [Fact]
    public void ActivateSelectedCommandMakesBrowsedServerActive()
    {
        var servers = new ServersViewModel(new IpcService(), new QrCodeService());
        var first = CreateServer("first");
        var second = CreateServer("second");
        servers.Servers.Add(first);
        servers.Servers.Add(second);
        servers.ActiveServerId = first.Id;
        ServerItemViewModel? requested = null;
        servers.ActiveServerRequested += (_, server) => requested = server;

        servers.SelectedServer = first;
        Assert.False(servers.ActivateSelectedCommand.CanExecute(null));

        servers.SelectedServer = second;
        Assert.True(servers.ActivateSelectedCommand.CanExecute(null));
        servers.ActivateSelectedCommand.Execute(null);

        Assert.Same(second, requested);
        Assert.Equal(second.Id, servers.ActiveServerId);
        Assert.True(servers.IsSelectedServerActive);
        Assert.Same(second, servers.SelectedServer);
    }

    [Fact]
    public void FilterKeepsVisibleSelectionAndFallsBackWhenHidden()
    {
        var servers = new ServersViewModel(new IpcService(), new QrCodeService());
        var alpha = CreateServer("alpha", displayName: "Alpha");
        var beta = CreateServer("beta", displayName: "Beta");
        var gamma = CreateServer("gamma", displayName: "Gamma");
        servers.Servers.Add(alpha);
        servers.Servers.Add(beta);
        servers.Servers.Add(gamma);

        servers.SelectedServer = beta;
        servers.SearchText = "beta";
        Assert.Same(beta, servers.SelectedServer);

        servers.SearchText = "gamma";
        Assert.Single(servers.FilteredServers);
        Assert.Same(gamma, servers.SelectedServer);

        servers.SearchText = string.Empty;
        Assert.Equal(3, servers.FilteredServers.Count);
        Assert.Same(gamma, servers.SelectedServer);
    }

    [Fact]
    public void MultiTokenSearchStatusFilterAndResetFilters()
    {
        var checkedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var servers = new ServersViewModel(new IpcService(), new QrCodeService());
        var working = CreateServer(
            "working",
            displayName: "Alpha Node",
            country: "Germany",
            source: "Public list",
            checkedAt: checkedAt,
            success: true,
            latencyMs: 42);
        var failed = CreateServer(
            "failed",
            displayName: "Alpha Backup",
            country: "Germany",
            source: "Public list",
            checkedAt: checkedAt,
            success: false);
        var uncheckedServer = CreateServer(
            "unchecked",
            displayName: "Beta Node",
            country: "France",
            source: "Private list");
        servers.Servers.Add(working);
        servers.Servers.Add(failed);
        servers.Servers.Add(uncheckedServer);

        servers.SearchText = "alpha public";
        Assert.Equal(2, servers.FilteredServers.Count);
        Assert.True(servers.HasActiveFilters);

        servers.StatusFilter = ServerStatusFilter.Working;
        Assert.Single(servers.FilteredServers);
        Assert.Same(working, servers.FilteredServers[0]);
        Assert.Same(working, servers.SelectedServer);
        Assert.Contains("1", servers.ResultSummary);
        Assert.Contains("3", servers.ResultSummary);

        servers.StatusFilter = ServerStatusFilter.Failed;
        Assert.Single(servers.FilteredServers);
        Assert.Same(failed, servers.FilteredServers[0]);

        servers.SearchText = "beta private";
        Assert.Empty(servers.FilteredServers);
        servers.StatusFilter = ServerStatusFilter.Unchecked;
        Assert.Single(servers.FilteredServers);
        Assert.Same(uncheckedServer, servers.FilteredServers[0]);

        servers.SearchText = "alpha public";
        servers.StatusFilter = ServerStatusFilter.Working;
        servers.FavoritesOnly = true;
        Assert.Empty(servers.FilteredServers);
        Assert.Null(servers.SelectedServer);
        Assert.True(servers.IsServerListEmpty);

        Assert.True(servers.ResetFiltersCommand.CanExecute(null));
        servers.ResetFiltersCommand.Execute(null);

        Assert.Equal(string.Empty, servers.SearchText);
        Assert.Equal(ServerStatusFilter.Any, servers.StatusFilter);
        Assert.False(servers.FavoritesOnly);
        Assert.Equal(3, servers.FilteredServers.Count);
        Assert.False(servers.HasActiveFilters);
        Assert.False(servers.ResetFiltersCommand.CanExecute(null));
        Assert.NotNull(servers.SelectedServer);
    }

    [Fact]
    public void SelectBestServerActivatesFastestWorkingServerAndScrolls()
    {
        var checkedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var servers = new ServersViewModel(new IpcService(), new QrCodeService());
        var failedFast = CreateServer("failed-fast", checkedAt: checkedAt, success: false, latencyMs: 5);
        var slow = CreateServer("slow", checkedAt: checkedAt, success: true, latencyMs: 90);
        var fastest = CreateServer("fastest", checkedAt: checkedAt, success: true, latencyMs: 30);
        var medium = CreateServer("medium", checkedAt: checkedAt, success: true, latencyMs: 60);
        servers.Servers.Add(failedFast);
        servers.Servers.Add(slow);
        servers.Servers.Add(fastest);
        servers.Servers.Add(medium);
        servers.SortField = ServerSortField.Name;
        servers.SelectedServer = slow;
        ServerItemViewModel? activated = null;
        ServerItemViewModel? scrolled = null;
        servers.ActiveServerRequested += (_, server) => activated = server;
        servers.ScrollToServerRequested += (_, server) => scrolled = server;

        Assert.True(servers.SelectBestServerCommand.CanExecute(null));
        servers.SelectBestServerCommand.Execute(null);

        Assert.Same(fastest, activated);
        Assert.Same(fastest, scrolled);
        Assert.Same(fastest, servers.SelectedServer);
        Assert.Equal(fastest.Id, servers.ActiveServerId);
        Assert.True(fastest.IsActive);
        Assert.True(servers.IsSelectedServerActive);
    }

    [Fact]
    public async Task EnsureLoadedSkipsIpcWhenServersAlreadyPresent()
    {
        var servers = new ServersViewModel(new IpcService(), new QrCodeService());
        servers.Servers.Add(CreateServer("first"));

        var task = servers.EnsureLoadedAsync();

        Assert.True(task.IsCompletedSuccessfully);
        Assert.False(servers.IsBusy);
        await task;

        servers.MarkLocalUpdate();
        Assert.True(servers.WasLocallyUpdatedRecently(TimeSpan.FromSeconds(5)));
        Assert.False(servers.WasLocallyUpdatedRecently(TimeSpan.Zero));

        servers.SelectedServer = servers.Servers[0];
        Assert.True(servers.WasUserActiveRecently(TimeSpan.FromSeconds(5)));
        Assert.False(servers.WasUserActiveRecently(TimeSpan.Zero));
    }

    [Fact]
    public async Task DashboardKeepsActiveServerWhenListSelectionChanges()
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

            // The dashboard persists the active server in the background; wait for the
            // atomic move so the temp directory is not deleted while the write is active.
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

    private static ServerItemViewModel CreateServer(
        string id,
        string? displayName = null,
        string? country = null,
        string? source = null,
        string protocol = nameof(ServerProtocol.VLess),
        bool isFavorite = false,
        DateTimeOffset? checkedAt = null,
        bool? success = null,
        int? latencyMs = null) =>
        ServerItemViewModel.FromSummary(new ServerSummary
        {
            Id = id,
            Protocol = protocol,
            Host = id + ".example.com",
            Port = 443,
            DisplayName = displayName ?? id,
            Country = country,
            Source = source,
            IsFavorite = isFavorite,
            IsEnabled = true,
            LastCheckedAt = checkedAt,
            LastSuccessAt = checkedAt is not null && success == true ? checkedAt : null,
            LastError = checkedAt is not null && success == false ? "timeout" : null,
            LatencyMs = latencyMs,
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
