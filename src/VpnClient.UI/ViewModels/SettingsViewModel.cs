using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using VpnClient.Contracts;
using VpnClient.UI.Services;
using Wpf.Ui.Controls;

namespace VpnClient.UI.ViewModels;

public sealed class ServiceHello
{
    public int ProtocolVersion { get; init; }

    public List<string> Capabilities { get; init; } = [];
}

public sealed class SettingsViewModel : ViewModelBase
{
    private readonly IpcService _ipc;
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly IAutostartService _autostart;
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly DashboardViewModel _dashboard;
    private readonly ServersViewModel _servers;
    private readonly SourcesViewModel _sources;
    private readonly ProgramsViewModel _programs;
    private readonly LogsViewModel _logs;
    private readonly IUpdateChecker _updateChecker;
    private readonly CancellationTokenSource _disposeCts = new();

    private bool _serviceOnline;
    private string _serviceDetail = string.Empty;
    private int _protocolVersion = Ipc.ProtocolVersion;
    private bool _isBusy;
    private bool _isCheckingUpdates;
    private SettingsSnapshot? _snapshot;
    private bool _snapshotKillSwitch;
    private bool _snapshotAutostart;
    private bool _snapshotRuntimeFailover;
    private VpnConnectionMode _snapshotConnectionMode;
    private bool _snapshotSplitTunnelingEnabled;
    private string? _snapshotSplitProfileId;

    public SettingsViewModel(
        IpcService ipc,
        SettingsService settings,
        ThemeService theme,
        IAutostartService autostart,
        DashboardViewModel dashboard,
        ServersViewModel servers,
        SourcesViewModel sources,
        ProgramsViewModel programs,
        LogsViewModel logs,
        IUpdateChecker? updateChecker = null)
    {
        _ipc = ipc;
        _settings = settings;
        _theme = theme;
        _autostart = autostart;
        _dashboard = dashboard;
        _servers = servers;
        _sources = sources;
        _programs = programs;
        _logs = logs;
        _updateChecker = updateChecker ?? new UpdateChecker();

        CheckServiceCommand = new AsyncRelayCommand(CheckServiceAsync, () => !IsBusy);
        ReloadRenderOptionsCommand = new AsyncRelayCommand(ReloadRenderOptionsAsync, () => !IsBusy);
        ResetCommand = new AsyncRelayCommand(ResetAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        CancelCommand = new AsyncRelayCommand(CancelAsync);
        ApplyRenderOptionsCommand = new AsyncRelayCommand(ApplyRenderOptionsAsync);
        RunConnectBestCommand = new AsyncRelayCommand(RunConnectBestAsync, () => !IsBusy);
        CheckUpdatesCommand = new AsyncRelayCommand(CheckForUpdatesAsync, () => !IsCheckingUpdates);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "MVVM binding property exposed for XAML consumers.")]
    public string AppVersionText => AppVersion.Display;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "MVVM binding property exposed for XAML consumers.")]
    public string RepositoryUrl => UpdateChecker.RepositoryUrl;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "MVVM binding property exposed for XAML consumers.")]
    public string ReleasesUrl => UpdateChecker.ReleasesUrl;

    public bool IsCheckingUpdates
    {
        get => _isCheckingUpdates;
        private set
        {
            if (SetProperty(ref _isCheckingUpdates, value))
            {
                CheckUpdatesCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public ObservableCollection<string> Languages { get; } =
    [
        LocalizationService.Russian,
        LocalizationService.English,
        LocalizationService.French,
        LocalizationService.German,
    ];

    public ObservableCollection<string> Themes { get; } =
    [
        UiSettings.ThemeSystem,
        UiSettings.ThemeLight,
        UiSettings.ThemeDark,
    ];

    public ObservableCollection<VpnConnectionMode> ConnectionModes { get; } = [VpnConnectionMode.Tunnel, VpnConnectionMode.SystemProxy];

    public ObservableCollection<string> ConnectBestProtocols { get; } = [];

    public ObservableCollection<string> ConnectBestCountries { get; } = [];

    public ObservableCollection<SourceSummary> ConnectBestSources { get; } = [];

    public ObservableCollection<SplitTunnelProfileSummary> Profiles { get; } = [];

    public IAsyncRelayCommand CheckServiceCommand { get; }

    public IAsyncRelayCommand ReloadRenderOptionsCommand { get; }

    public IAsyncRelayCommand ResetCommand { get; }

    public IAsyncRelayCommand SaveCommand { get; }

    public IAsyncRelayCommand CancelCommand { get; }

    public IAsyncRelayCommand ApplyRenderOptionsCommand { get; }

    public IAsyncRelayCommand RunConnectBestCommand { get; }

    public IAsyncRelayCommand CheckUpdatesCommand { get; }

    public string Language
    {
        get => _loc.Language;
        set
        {
            if (!LocalizationService.IsSupported(value))
            {
                return;
            }

            _loc.SetLanguage(value);
            _settings.Current.Language = _loc.Language;
            _ = _settings.SaveAsync();
            OnPropertyChanged();
        }
    }

    public string Theme
    {
        get => _settings.Current.Theme;
        set
        {
            _settings.Current.Theme = value;
            _theme.Apply(value);
            _ = _settings.SaveAsync();
            OnPropertyChanged();
        }
    }

    public bool CloseToTray
    {
        get => _settings.Current.CloseToTray;
        set
        {
            _settings.Current.CloseToTray = value;
            _ = _settings.SaveAsync();
            OnPropertyChanged();
        }
    }

    public bool Autostart
    {
        get
        {
            try
            {
                var enabled = _autostart.IsEnabled();
                _settings.Current.Autostart = enabled;
                return enabled;
            }
            catch
            {
                return _settings.Current.Autostart;
            }
        }
        set
        {
            try
            {
                _autostart.SetEnabled(value);
                _settings.Current.Autostart = value;
                _ = _settings.SaveAsync();
                ClearStatus();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or System.Security.SecurityException)
            {
                SetStatus(_loc.T("OperationFailed") + " " + (IpcService.Sanitize(ex.Message) ?? string.Empty), InfoBarSeverity.Error);
            }

            OnPropertyChanged();
        }
    }

    public bool Notifications
    {
        get => _settings.Current.Notifications;
        set
        {
            _settings.Current.Notifications = value;
            _ = _settings.SaveAsync();
            OnPropertyChanged();
        }
    }

    public VpnConnectionMode ConnectionMode
    {
        get => _dashboard.Mode;
        set
        {
            _dashboard.Mode = value;
            OnPropertyChanged();
        }
    }

    public bool ServiceOnline
    {
        get => _serviceOnline;
        private set => SetProperty(ref _serviceOnline, value);
    }

    public string ServiceDetail
    {
        get => _serviceDetail;
        private set => SetProperty(ref _serviceDetail, IpcService.Sanitize(value) ?? string.Empty);
    }

    public int ProtocolVersion
    {
        get => _protocolVersion;
        private set => SetProperty(ref _protocolVersion, value);
    }

    public ObservableCollection<string> Capabilities { get; } = [];

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                CheckServiceCommand.NotifyCanExecuteChanged();
                ReloadRenderOptionsCommand.NotifyCanExecuteChanged();
                RunConnectBestCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool KillSwitchRequested
    {
        get => _settings.Current.KillSwitchRequested;
        set
        {
            _ = SetKillSwitchAsync(value);
            OnPropertyChanged();
        }
    }

    public bool RuntimeFailover
    {
        get => _runtimeFailover;
        set
        {
            if (SetProperty(ref _runtimeFailover, value))
            {
                _ = ApplyRuntimeHealthAsync(value);
            }
        }
    }

    private bool _runtimeFailover = true;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "MVVM capability property exposed for UI consumers.")]
    public bool KillSwitchSupported => true;

    public async Task SetKillSwitchAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        try
        {
            await _ipc.SendAsync(IpcCommands.SetKillSwitch, new KillSwitchRequest { Enabled = enabled }, cancellationToken).ConfigureAwait(true);
            _settings.Current.KillSwitchRequested = enabled;
            await _settings.SaveAsync(cancellationToken).ConfigureAwait(true);
            ClearStatus();
        }
        catch (OperationCanceledException)
        {
            SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            _settings.Current.KillSwitchRequested = !enabled;
            SetStatus(_loc.T("OperationFailed") + " " + (IpcService.Sanitize(ex.Message) ?? string.Empty), InfoBarSeverity.Error);
        }

        OnPropertyChanged(nameof(KillSwitchRequested));
    }

    // Render options. Service Stage5 additive IPC SetRenderOptions, если сервис его поддерживает.
    public bool BlockIpv6
    {
        get => _settings.Current.BlockIpv6;
        set
        {
            _settings.Current.BlockIpv6 = value;
            OnPropertyChanged(nameof(BlockIpv6));
            OnPropertyChanged(nameof(IncludeIpv6Address));
            _ = ApplyRenderOptionsAsync();
        }
    }

    public bool IncludeIpv6Address
    {
        get => _settings.Current.IncludeIpv6Address && !BlockIpv6;
        set
        {
            _settings.Current.IncludeIpv6Address = value;
            OnPropertyChanged(nameof(IncludeIpv6Address));
            _ = ApplyRenderOptionsAsync();
        }
    }

    public bool LanBypass
    {
        get => _settings.Current.LanBypass;
        set
        {
            _settings.Current.LanBypass = value;
            OnPropertyChanged(nameof(LanBypass));
            _ = ApplyRenderOptionsAsync();
        }
    }

    public bool DnsLeakProtection
    {
        get => _settings.Current.DnsLeakProtection;
        set
        {
            _settings.Current.DnsLeakProtection = value;
            OnPropertyChanged(nameof(DnsLeakProtection));
            _ = ApplyRenderOptionsAsync();
        }
    }

    public bool DnsStrict
    {
        get => _settings.Current.DnsStrict;
        set
        {
            _settings.Current.DnsStrict = value;
            OnPropertyChanged();
            _ = ApplyRenderOptionsAsync();
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "MVVM capability property exposed for UI consumers.")]
    public bool RenderOptionsSupported => true; // additive IPC command; service check в CheckService.

    // Split tunneling master/profile.
    public bool SplitTunnelingEnabled
    {
        get => _programs.IsEnabled;
        set
        {
            _ = _programs.SetEnabledAsync(value);
            OnPropertyChanged();
        }
    }

    public string? SplitTunnelingProfileId
    {
        get => _programs.SelectedProfile?.Id;
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                _ = _programs.SelectProfileAsync(value);
                OnPropertyChanged();
            }
        }
    }

    // Connect Best.
    public string? ConnectBestProtocol
    {
        get => _dashboard.ConnectBestProtocol;
        set
        {
            _dashboard.ConnectBestProtocol = value;
            OnPropertyChanged();
        }
    }

    public string? ConnectBestCountry
    {
        get => _dashboard.ConnectBestCountry;
        set
        {
            _dashboard.ConnectBestCountry = value;
            OnPropertyChanged();
        }
    }

    public bool ConnectBestFavoritesOnly
    {
        get => _dashboard.ConnectBestFavoritesOnly;
        set
        {
            _dashboard.ConnectBestFavoritesOnly = value;
            OnPropertyChanged();
        }
    }

    public string? ConnectBestSourceId
    {
        get => _dashboard.ConnectBestSourceId;
        set
        {
            _dashboard.ConnectBestSourceId = value;
            OnPropertyChanged();
        }
    }

    public bool ConnectBestCheckServers
    {
        get => _dashboard.ConnectBestCheckServers;
        set
        {
            _dashboard.ConnectBestCheckServers = value;
            OnPropertyChanged();
        }
    }

    // Для биндинга ComboBox SourceId. DisplayMemberPath="Name", SelectedValuePath="Id".
    public ObservableCollection<SourceSummary> ConnectBestSourceOptions => ConnectBestSources;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _loc.SetLanguage(_settings.Current.Language);
        _theme.Apply(_settings.Current.Theme);
        RebuildProfiles();
        RebuildConnectBestOptions();
        await CheckServiceAsync(cancellationToken).ConfigureAwait(true);
        await ReloadRenderOptionsAsync(cancellationToken).ConfigureAwait(true);
        await ReloadRuntimeHealthAsync(cancellationToken).ConfigureAwait(true);
        CaptureCancelSnapshot();
    }

    private void CaptureCancelSnapshot()
    {
        _snapshot = CaptureSnapshot();
        _snapshotKillSwitch = KillSwitchRequested;
        _snapshotRuntimeFailover = RuntimeFailover;
        try
        {
            _snapshotAutostart = _autostart.IsEnabled();
        }
        catch
        {
            _snapshotAutostart = _settings.Current.Autostart;
        }

        _snapshotConnectionMode = _dashboard.Mode;
        _snapshotSplitTunnelingEnabled = _programs.IsEnabled;
        _snapshotSplitProfileId = _programs.SelectedProfile?.Id;
    }

    private SettingsSnapshot CaptureSnapshot()
    {
        return new SettingsSnapshot(
            _settings.Current.Language,
            _settings.Current.Theme,
            _settings.Current.CloseToTray,
            _settings.Current.Notifications,
            _settings.Current.ConnectionMode,
            _settings.Current.KillSwitchRequested,
            _settings.Current.BlockIpv6,
            _settings.Current.IncludeIpv6Address,
            _settings.Current.LanBypass,
            _settings.Current.DnsLeakProtection,
            _settings.Current.DnsStrict,
            _settings.Current.Autostart,
            ConnectBestProtocol,
            ConnectBestCountry,
            ConnectBestFavoritesOnly,
            ConnectBestSourceId,
            ConnectBestCheckServers,
            SplitTunnelingEnabled,
            SplitTunnelingProfileId);
    }

    public async Task CheckServiceAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _ipc.SendAsync(IpcCommands.Ping, cancellationToken: cancellationToken).ConfigureAwait(true);
            var hello = await _ipc.SendAsync<ServiceHello>(IpcCommands.Hello, cancellationToken: cancellationToken).ConfigureAwait(true);
            ServiceOnline = true;
            ProtocolVersion = hello?.ProtocolVersion ?? Ipc.ProtocolVersion;
            Capabilities.Clear();
            foreach (var capability in hello?.Capabilities ?? [])
            {
                Capabilities.Add(capability);
            }

            var status = await _ipc.GetStatusAsync(cancellationToken).ConfigureAwait(true);
            ServiceDetail = status is null
                ? _loc.T("ServiceOnline")
                : $"{_loc.T("ServiceOnline")}; {_loc.T(DashboardViewModel.StateKey(status.State))}";
            RebuildProfiles();
            RebuildConnectBestOptions();
            ClearStatus();
        }
        catch (Exception ex)
        {
            ServiceOnline = false;
            ServiceDetail = _loc.T("ServiceOffline");
            SetStatus(_loc.T("NoService") + " " + (IpcService.Sanitize(ex.Message) ?? string.Empty), InfoBarSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ReloadRenderOptionsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var state = await _ipc.SendAsync<RenderOptionsState>(IpcCommands.SetRenderOptions, new RenderOptionsRequest(), cancellationToken).ConfigureAwait(true);
            if (state is not null)
            {
                _settings.Current.BlockIpv6 = state.BlockIpv6;
                _settings.Current.IncludeIpv6Address = state.IncludeIpv6Address;
                _settings.Current.LanBypass = state.LanBypass;
                _settings.Current.DnsLeakProtection = state.DnsLeakProtection;
                _settings.Current.DnsStrict = state.StrictRoute;
                OnPropertyChanged(nameof(BlockIpv6));
                OnPropertyChanged(nameof(IncludeIpv6Address));
                OnPropertyChanged(nameof(LanBypass));
                OnPropertyChanged(nameof(DnsLeakProtection));
                OnPropertyChanged(nameof(DnsStrict));
                await _settings.SaveAsync(cancellationToken).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is IpcException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Сервис может не поддерживать additive runtime-команду; локальные значения сохраняются.
            _ = ex;
        }
    }

    public async Task ApplyRenderOptionsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _ipc.SendAsync(
                IpcCommands.SetRenderOptions,
                new RenderOptionsRequest
                {
                    BlockIpv6 = BlockIpv6,
                    IncludeIpv6Address = IncludeIpv6Address,
                    LanBypass = LanBypass,
                    DnsLeakProtection = DnsLeakProtection,
                    StrictRoute = DnsStrict,
                },
                cancellationToken).ConfigureAwait(true);
            await _settings.SaveAsync(cancellationToken).ConfigureAwait(true);
            ClearStatus();
        }
        catch (Exception ex) when (ex is IpcException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Опция может применяться только из конфигурации сервиса; не ломаем UI.
            SetStatus(IpcService.Sanitize(ex.Message) ?? _loc.T("RenderOptionsUnsupported"), InfoBarSeverity.Warning);
        }
    }

    private async Task ReloadRuntimeHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var state = await _ipc.SendAsync<RuntimeHealthState>(
                IpcCommands.GetRuntimeHealth,
                cancellationToken: cancellationToken).ConfigureAwait(true);
            if (state is not null)
            {
                SyncRuntimeFailover(state.Enabled);
            }
        }
        catch (Exception ex) when (ex is IpcException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Older service without runtime health support: keep the local default.
            _ = ex;
        }
    }

    private async Task ApplyRuntimeHealthAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        try
        {
            var state = await _ipc.SendAsync<RuntimeHealthState>(
                IpcCommands.SetRuntimeHealth,
                new RuntimeHealthRequest { Enabled = enabled },
                cancellationToken).ConfigureAwait(true);
            if (state is not null)
            {
                SyncRuntimeFailover(state.Enabled);
            }

            ClearStatus();
        }
        catch (Exception ex) when (ex is IpcException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SyncRuntimeFailover(!enabled);
            SetStatus(_loc.T("OperationFailed") + " " + (IpcService.Sanitize(ex.Message) ?? string.Empty), InfoBarSeverity.Error);
        }
    }

    private void SyncRuntimeFailover(bool enabled)
    {
        if (_runtimeFailover == enabled)
        {
            return;
        }

        _runtimeFailover = enabled;
        OnPropertyChanged(nameof(RuntimeFailover));
    }

    private async Task RunConnectBestAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _dashboard.ConnectBestCommand.ExecuteAsync(null).ConfigureAwait(true);
            _ = cancellationToken;
        }
        catch (Exception ex)
        {
            SetStatus(IpcService.Sanitize(ex.Message) ?? _loc.T("OperationFailed"), InfoBarSeverity.Error);
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        await _settings.SaveAsync(cancellationToken).ConfigureAwait(true);
        SetStatus(_loc.T("SettingsSaved"), InfoBarSeverity.Success);
    }

    private async Task CancelAsync(CancellationToken cancellationToken = default)
    {
        if (_snapshot is null)
        {
            return;
        }

        var snapshot = _snapshot;
        try
        {
            _settings.Current.Language = snapshot.Language;
            _settings.Current.Theme = snapshot.Theme;
            _settings.Current.CloseToTray = snapshot.CloseToTray;
            _settings.Current.Notifications = snapshot.Notifications;
            _settings.Current.ConnectionMode = snapshot.ConnectionMode;
            _settings.Current.KillSwitchRequested = snapshot.KillSwitchRequested;
            _settings.Current.BlockIpv6 = snapshot.BlockIpv6;
            _settings.Current.IncludeIpv6Address = snapshot.IncludeIpv6Address;
            _settings.Current.LanBypass = snapshot.LanBypass;
            _settings.Current.DnsLeakProtection = snapshot.DnsLeakProtection;
            _settings.Current.DnsStrict = snapshot.DnsStrict;
            _settings.Current.Autostart = snapshot.Autostart;

            ConnectBestProtocol = snapshot.ConnectBestProtocol;
            ConnectBestCountry = snapshot.ConnectBestCountry;
            ConnectBestFavoritesOnly = snapshot.ConnectBestFavoritesOnly;
            ConnectBestSourceId = snapshot.ConnectBestSourceId;
            ConnectBestCheckServers = snapshot.ConnectBestCheckServers;

            _loc.SetLanguage(snapshot.Language);
            _theme.Apply(snapshot.Theme);
            _dashboard.Mode = snapshot.ConnectionMode;

            try
            {
                _autostart.SetEnabled(_snapshotAutostart);
                _settings.Current.Autostart = _snapshotAutostart;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or System.Security.SecurityException)
            {
                SetStatus(IpcService.Sanitize(ex.Message) ?? _loc.T("OperationFailed"), InfoBarSeverity.Error);
            }

            if (_programs.IsEnabled != _snapshotSplitTunnelingEnabled)
            {
                await _programs.SetEnabledAsync(_snapshotSplitTunnelingEnabled).ConfigureAwait(true);
            }

            if (!string.IsNullOrWhiteSpace(_snapshotSplitProfileId)
                && _snapshotSplitProfileId != _programs.SelectedProfile?.Id)
            {
                await _programs.SelectProfileAsync(_snapshotSplitProfileId, cancellationToken).ConfigureAwait(true);
            }

            if (_dashboard.KillSwitch != _snapshotKillSwitch)
            {
                await SetKillSwitchAsync(_snapshotKillSwitch, cancellationToken).ConfigureAwait(true);
            }

            if (RuntimeFailover != _snapshotRuntimeFailover)
            {
                await ApplyRuntimeHealthAsync(_snapshotRuntimeFailover, cancellationToken).ConfigureAwait(true);
            }

            await ApplyRenderOptionsAsync(cancellationToken).ConfigureAwait(true);
            await _settings.SaveAsync(cancellationToken).ConfigureAwait(true);
            OnPropertyChanged(string.Empty);
        }
        catch (OperationCanceledException)
        {
            SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            SetStatus(_loc.T("OperationFailed") + " " + (IpcService.Sanitize(ex.Message) ?? string.Empty), InfoBarSeverity.Error);
        }
    }

    private async Task CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        if (IsCheckingUpdates)
        {
            return;
        }

        IsCheckingUpdates = true;
        SetStatus(_loc.T("CheckingUpdates"), InfoBarSeverity.Informational);
        try
        {
            var result = await _updateChecker.CheckAsync(AppVersion.Release, cancellationToken).ConfigureAwait(true);
            if (!result.Succeeded)
            {
                var message = string.IsNullOrWhiteSpace(result.Error)
                    ? _loc.T("UpdateCheckUnavailable")
                    : _loc.T("UpdateCheckFailed", result.Error);
                SetStatus(message, InfoBarSeverity.Error);
            }
            else if (result.IsUpdateAvailable)
            {
                var latest = "v" + (result.LatestVersion ?? string.Empty);
                SetStatus(_loc.T("UpdateAvailableFormat", latest, AppVersion.Display), InfoBarSeverity.Warning);
            }
            else
            {
                SetStatus(_loc.T("UpToDate", AppVersion.Display), InfoBarSeverity.Success);
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            SetStatus(_loc.T("UpdateCheckFailed", IpcService.Sanitize(ex.Message) ?? _loc.T("UpdateCheckUnavailable")), InfoBarSeverity.Error);
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    private async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        await _settings.ResetAsync(cancellationToken).ConfigureAwait(true);
        _loc.SetLanguage(_settings.Current.Language);
        _theme.Apply(_settings.Current.Theme);
        _dashboard.Mode = _settings.Current.ConnectionMode;
        OnPropertyChanged(string.Empty);
    }

    private void RebuildProfiles()
    {
        Profiles.Clear();
        foreach (var profile in _programs.Profiles)
        {
            Profiles.Add(new SplitTunnelProfileSummary { Id = profile.Id, Name = profile.Name });
        }

        OnPropertyChanged(nameof(SplitTunnelingProfileId));
    }

    private void RebuildConnectBestOptions()
    {
        var protocols = _servers.Servers.Select(static server => server.Protocol).Distinct(StringComparer.OrdinalIgnoreCase);
        Replace(ConnectBestProtocols, protocols);
        Replace(ConnectBestCountries, _servers.Servers.Select(static server => server.Country).Where(static country => !string.IsNullOrWhiteSpace(country)).Cast<string>());

        ConnectBestSources.Clear();
        foreach (var source in _sources.Sources)
        {
            ConnectBestSources.Add(source.Summary);
        }
    }

    private static void Replace(ObservableCollection<string> target, IEnumerable<string> values)
    {
        target.Clear();
        foreach (var value in values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            target.Add(value);
        }
    }

    public override async ValueTask DisposeAsync()
    {
        _disposeCts.Cancel();
        _disposeCts.Dispose();
        await base.DisposeAsync().ConfigureAwait(false);
    }
}

public sealed record SplitTunnelProfileSummary
{
    public required string Id { get; init; }

    public required string Name { get; init; }
}

internal sealed record SettingsSnapshot(
    string Language,
    string Theme,
    bool CloseToTray,
    bool Notifications,
    VpnConnectionMode ConnectionMode,
    bool KillSwitchRequested,
    bool BlockIpv6,
    bool IncludeIpv6Address,
    bool LanBypass,
    bool DnsLeakProtection,
    bool DnsStrict,
    bool Autostart,
    string? ConnectBestProtocol,
    string? ConnectBestCountry,
    bool ConnectBestFavoritesOnly,
    string? ConnectBestSourceId,
    bool ConnectBestCheckServers,
    bool SplitTunnelingEnabled,
    string? SplitTunnelingProfileId);
