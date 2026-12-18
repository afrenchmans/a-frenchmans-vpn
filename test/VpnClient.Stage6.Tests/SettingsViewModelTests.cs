using System.Reflection;
using VpnClient.Contracts;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.Stage6.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task CancelRestoresCapturedLocalAndConnectBestSettingsWhenServiceCallsAreCancelled()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = new SettingsService();
            typeof(SettingsService).GetField("_settingsPath", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(settings, Path.Combine(directory, "ui-settings.json"));

            settings.Current.CloseToTray = true;
            settings.Current.Language = LocalizationService.Russian;
            settings.Current.ConnectBest.Protocol = "VLess";
            settings.Current.ConnectBest.Country = "DE";

            var viewModel = CreateViewModel(settings);

            typeof(SettingsViewModel).GetMethod("CaptureCancelSnapshot", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(viewModel, []);

            viewModel.CloseToTray = false;
            viewModel.ConnectBestProtocol = "Trojan";
            viewModel.ConnectBestCountry = "JP";
            viewModel.ConnectBestFavoritesOnly = true;

            var cancelAsync = typeof(SettingsViewModel).GetMethod("CancelAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                ?? throw new InvalidOperationException("CancelAsync missing.");
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();
            var task = (Task)cancelAsync.Invoke(viewModel, [cancellation.Token])!;
            await task;

            Assert.True(viewModel.CloseToTray);
            Assert.Equal("VLess", viewModel.ConnectBestProtocol);
            Assert.Equal("DE", viewModel.ConnectBestCountry);
            Assert.False(viewModel.ConnectBestFavoritesOnly);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RuntimeFailoverSyncFollowsServiceValueEvenWhenItMatchesSnapshot()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = new SettingsService();
            typeof(SettingsService).GetField("_settingsPath", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(settings, Path.Combine(directory, "ui-settings.json"));

            var viewModel = CreateViewModel(settings);
            var field = typeof(SettingsViewModel).GetField("_runtimeFailover", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("_runtimeFailover field missing.");
            var sync = typeof(SettingsViewModel).GetMethod("SyncRuntimeFailover", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("SyncRuntimeFailover method missing.");

            // Simulates CancelAsync restoring the snapshot after the user toggled the checkbox:
            // the local value differs from the value the service confirmed.
            field.SetValue(viewModel, false);
            sync.Invoke(viewModel, [true]);

            Assert.True(viewModel.RuntimeFailover);

            sync.Invoke(viewModel, [false]);
            Assert.False(viewModel.RuntimeFailover);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static SettingsViewModel CreateViewModel(SettingsService settings)
    {
        var ipc = new IpcService();
        var servers = new ServersViewModel(ipc, new QrCodeService());
        var programs = new ProgramsViewModel(ipc, new AppIconService());
        var logs = new LogsViewModel(ipc);
        var sources = new SourcesViewModel(ipc, servers);
        var tray = new TrayService(settings);
        var dashboard = new DashboardViewModel(ipc, servers, programs, logs, settings, tray);
        var autostart = new FakeAutostart();
        return new SettingsViewModel(ipc, settings, new ThemeService(), autostart, dashboard, servers, sources, programs, logs);
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientStage6Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class FakeAutostart : IAutostartService
    {
        public bool Enabled { get; private set; }

        public bool IsEnabled() => Enabled;

        public void SetEnabled(bool enabled) => Enabled = enabled;
    }
}
