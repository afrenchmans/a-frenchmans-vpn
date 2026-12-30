using System.Text.Json;
using VpnClient.Contracts;
using VpnClient.Core.SplitTunneling;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;
using Wpf.Ui.Controls;

namespace VpnClient.Stage6.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task CancelRestoresCapturedLocalAndConnectBestSettings()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = new SettingsService(Path.Combine(directory, "ui-settings.json"));
            settings.Current.CloseToTray = true;
            settings.Current.Language = LocalizationService.Russian;
            settings.Current.ConnectBest.Protocol = "VLess";
            settings.Current.ConnectBest.Country = "DE";
            var backend = new FakeBackend();
            var ipc = new FakeIpcService { Responder = backend.Respond };
            await using var viewModel = CreateViewModel(settings, ipc);
            await viewModel.InitializeAsync();

            viewModel.CloseToTray = false;
            viewModel.ConnectBestProtocol = "Trojan";
            viewModel.ConnectBestCountry = "JP";
            viewModel.ConnectBestFavoritesOnly = true;

            await viewModel.CancelCommand.ExecuteAsync(null);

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
    public async Task CancelRestoresCapturedServiceRoutingModesWhenServiceCallsAreCancelled()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = new SettingsService(Path.Combine(directory, "ui-settings.json"));
            var backend = new FakeBackend();
            var ipc = new FakeIpcService { Responder = backend.Respond };
            await using var viewModel = CreateViewModel(settings, ipc, serviceRoutingDebounce: TimeSpan.FromMinutes(5));
            await viewModel.InitializeAsync();

            viewModel.AiRouting = ServiceRoutingMode.ThroughVpn;
            viewModel.YouTubeRouting = ServiceRoutingMode.Direct;
            viewModel.TelegramRouting = ServiceRoutingMode.ThroughVpn;
            Assert.Equal(0, backend.ServiceRoutingApplyCalls);

            backend.ServiceRoutingFailure = new OperationCanceledException("Service call canceled.");
            await viewModel.CancelCommand.ExecuteAsync(null);

            Assert.Equal(ServiceRoutingMode.Default, viewModel.AiRouting);
            Assert.Equal(ServiceRoutingMode.Default, viewModel.YouTubeRouting);
            Assert.Equal(ServiceRoutingMode.Default, viewModel.TelegramRouting);
            Assert.Equal(1, backend.ServiceRoutingApplyCalls);
            Assert.Equal(LocalizationService.Instance.T("OperationCanceled"), viewModel.StatusMessage);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RapidServiceRoutingChangesAreCoalescedIntoOneApply()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = new SettingsService(Path.Combine(directory, "ui-settings.json"));
            var backend = new FakeBackend
            {
                NextRoutingUpdate = new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart },
            };
            var ipc = new FakeIpcService { Responder = backend.Respond };
            await using var viewModel = CreateViewModel(settings, ipc, serviceRoutingDebounce: TimeSpan.FromMilliseconds(80));
            await viewModel.InitializeAsync();
            ipc.ClearRequests();

            viewModel.AiRouting = ServiceRoutingMode.ThroughVpn;
            viewModel.YouTubeRouting = ServiceRoutingMode.Direct;
            viewModel.TelegramRouting = ServiceRoutingMode.ThroughVpn;

            Assert.Equal(0, backend.ServiceRoutingApplyCalls);
            await WaitUntilAsync(() => backend.ServiceRoutingApplyCalls == 1);
            await Task.Delay(200);

            Assert.Equal(1, backend.ServiceRoutingApplyCalls);
            var routingRequest = Assert.Single(ipc.Requests, static request => request.Command == IpcCommands.SetServiceRouting);
            var payload = routingRequest.Payload.Deserialize<ServiceRoutingRequest>(IpcService.SerializerOptions);
            Assert.NotNull(payload);
            Assert.Equal(ServiceRoutingMode.ThroughVpn, payload.Ai);
            Assert.Equal(ServiceRoutingMode.Direct, payload.YouTube);
            Assert.Equal(ServiceRoutingMode.ThroughVpn, payload.Telegram);
            Assert.Equal(ServiceRoutingMode.ThroughVpn, backend.Routing.Ai);
            Assert.Equal(ServiceRoutingMode.Direct, backend.Routing.YouTube);
            Assert.Equal(ServiceRoutingMode.ThroughVpn, backend.Routing.Telegram);
            Assert.Equal(LocalizationService.Instance.T("RuleSetOnlyNoRestart"), viewModel.StatusMessage);
            Assert.Equal(InfoBarSeverity.Success, viewModel.StatusSeverity);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task FailedServiceRoutingApplyRollsBackToLastConfirmedState()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = new SettingsService(Path.Combine(directory, "ui-settings.json"));
            var backend = new FakeBackend
            {
                Routing = new ServiceRoutingOptions { YouTube = ServiceRoutingMode.Direct },
            };
            var ipc = new FakeIpcService { Responder = backend.Respond };
            await using var viewModel = CreateViewModel(settings, ipc, serviceRoutingDebounce: TimeSpan.FromMilliseconds(40));
            await viewModel.InitializeAsync();
            Assert.Equal(ServiceRoutingMode.Direct, viewModel.YouTubeRouting);
            ipc.ClearRequests();
            backend.ServiceRoutingFailure = new IpcException(nameof(TunnelFailureKind.Internal), "boom");

            viewModel.YouTubeRouting = ServiceRoutingMode.ThroughVpn;

            await WaitUntilAsync(() => viewModel.YouTubeRouting == ServiceRoutingMode.Direct && viewModel.StatusSeverity == InfoBarSeverity.Error);
            Assert.Equal(ServiceRoutingMode.Direct, viewModel.YouTubeRouting);
            Assert.Equal(ServiceRoutingMode.Default, viewModel.AiRouting);
            Assert.StartsWith(LocalizationService.Instance.T("OperationFailed"), viewModel.StatusMessage, StringComparison.Ordinal);
            var routingRequest = Assert.Single(ipc.Requests, static request => request.Command == IpcCommands.SetServiceRouting);
            var payload = routingRequest.Payload.Deserialize<ServiceRoutingRequest>(IpcService.SerializerOptions);
            Assert.NotNull(payload);
            Assert.Equal(ServiceRoutingMode.ThroughVpn, payload.YouTube);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ServiceRoutingIsIgnoredWhenServiceDoesNotAdvertiseCapability()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = new SettingsService(Path.Combine(directory, "ui-settings.json"));
            var backend = new FakeBackend
            {
                Hello = new ServiceHello { ProtocolVersion = Ipc.ProtocolVersion, Capabilities = [] },
            };
            var ipc = new FakeIpcService { Responder = backend.Respond };
            await using var viewModel = CreateViewModel(settings, ipc, serviceRoutingDebounce: TimeSpan.FromMilliseconds(40));
            await viewModel.InitializeAsync();

            viewModel.AiRouting = ServiceRoutingMode.Direct;

            await WaitUntilAsync(() => viewModel.AiRouting == ServiceRoutingMode.Default);
            Assert.DoesNotContain(ipc.Requests, static request => request.Command == IpcCommands.SetServiceRouting);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RuntimeFailoverSyncFollowsServiceValueEvenWhenItMatchesSnapshot()
    {
        var directory = CreateTempDirectory();
        try
        {
            var settings = new SettingsService(Path.Combine(directory, "ui-settings.json"));
            var backend = new FakeBackend();
            var ipc = new FakeIpcService { Responder = backend.Respond };
            await using var viewModel = CreateViewModel(settings, ipc);
            await viewModel.InitializeAsync();
            Assert.True(viewModel.RuntimeFailover);

            backend.RuntimeHealthResponse = false;
            await viewModel.SetRuntimeFailoverAsync(false);
            Assert.False(viewModel.RuntimeFailover);

            backend.RuntimeHealthResponse = true;
            await viewModel.SetRuntimeFailoverAsync(false);
            Assert.True(viewModel.RuntimeFailover);

            backend.RuntimeHealthResponse = false;
            await viewModel.SetRuntimeFailoverAsync(true);
            Assert.False(viewModel.RuntimeFailover);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static SettingsViewModel CreateViewModel(SettingsService settings, IIpcService ipc, TimeSpan? serviceRoutingDebounce = null)
    {
        var uiIpc = new IpcService();
        var servers = new ServersViewModel(uiIpc, new QrCodeService());
        var programs = new ProgramsViewModel(uiIpc, new AppIconService());
        var logs = new LogsViewModel(uiIpc);
        var sources = new SourcesViewModel(uiIpc, servers);
        var tray = new TrayService(settings);
        var dashboard = new DashboardViewModel(uiIpc, servers, programs, logs, settings, tray);
        var autostart = new FakeAutostart();
        return new SettingsViewModel(
            ipc,
            settings,
            new ThemeService(),
            autostart,
            dashboard,
            servers,
            sources,
            programs,
            logs,
            serviceRoutingDebounce: serviceRoutingDebounce);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Condition was not met in time.");
            }

            await Task.Delay(10);
        }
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

    private sealed class FakeBackend
    {
        public ServiceHello Hello { get; set; } = new()
        {
            ProtocolVersion = Ipc.ProtocolVersion,
            Capabilities = ["ServiceRouting"],
        };

        public ServiceRoutingOptions Routing { get; set; } = new();

        public bool? RuntimeHealthResponse { get; set; }

        public Exception? ServiceRoutingFailure { get; set; }

        public SplitTunnelUpdateResult? NextRoutingUpdate { get; set; }

        public int ServiceRoutingApplyCalls { get; private set; }

        public object? Respond(string command, JsonElement payload) => command switch
        {
            IpcCommands.Ping => new { Pong = true },
            IpcCommands.Hello => Hello,
            IpcCommands.GetStatus => new ConnectionStatus(),
            IpcCommands.SetRenderOptions => new RenderOptionsState
            {
                BlockIpv6 = true,
                LanBypass = true,
                DnsLeakProtection = true,
                StrictRoute = true,
            },
            IpcCommands.GetRuntimeHealth => new RuntimeHealthState { Enabled = RuntimeHealthResponse ?? true },
            IpcCommands.SetRuntimeHealth => HandleRuntimeHealth(payload),
            IpcCommands.SetServiceRouting => HandleServiceRouting(payload),
            _ => throw new InvalidOperationException("Unexpected IPC command: " + command),
        };

        private RuntimeHealthState HandleRuntimeHealth(JsonElement payload)
        {
            var request = payload.Deserialize<RuntimeHealthRequest>(IpcService.SerializerOptions) ?? new RuntimeHealthRequest { Enabled = true };
            return new RuntimeHealthState { Enabled = RuntimeHealthResponse ?? request.Enabled };
        }

        private ServiceRoutingState HandleServiceRouting(JsonElement payload)
        {
            var request = payload.Deserialize<ServiceRoutingRequest>(IpcService.SerializerOptions) ?? new ServiceRoutingRequest();
            if (request.Ai is null && request.YouTube is null && request.Telegram is null)
            {
                return ToState(Routing, update: null);
            }

            ServiceRoutingApplyCalls++;
            if (ServiceRoutingFailure is not null)
            {
                throw ServiceRoutingFailure;
            }

            Routing = new ServiceRoutingOptions
            {
                Ai = request.Ai ?? Routing.Ai,
                YouTube = request.YouTube ?? Routing.YouTube,
                Telegram = request.Telegram ?? Routing.Telegram,
            };
            return ToState(Routing, NextRoutingUpdate);
        }

        private static ServiceRoutingState ToState(ServiceRoutingOptions options, SplitTunnelUpdateResult? update) => new()
        {
            Ai = options.Ai,
            YouTube = options.YouTube,
            Telegram = options.Telegram,
            Update = update,
        };
    }
}
