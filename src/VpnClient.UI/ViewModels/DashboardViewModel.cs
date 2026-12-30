using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.UI.Services;
using Wpf.Ui.Controls;

namespace VpnClient.UI.ViewModels;

public sealed class DashboardViewModel : ViewModelBase
{
    private readonly IpcService _ipc;
    private readonly ServersViewModel _servers;
    private readonly ProgramsViewModel _programs;
    private readonly LogsViewModel _logs;
    private readonly SettingsService _settings;
    private readonly TrayService _tray;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SpeedChartWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SpeedSampleInterval = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan ServersEventRefreshDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LocalServerUpdateWindow = TimeSpan.FromSeconds(6);

    private TunnelState _state = TunnelState.Disconnected;
    private VpnConnectionMode _mode = VpnConnectionMode.Tunnel;
    private string _selectedServerId = string.Empty;
    private string _currentServerName = string.Empty;
    private string? _country;
    private int? _pingMs;
    private double _downloadKbps;
    private double _uploadKbps;
    private long _sessionDownloadBytes;
    private long _sessionUploadBytes;
    private DateTimeOffset? _connectedAt;
    private bool _killSwitch;
    private string? _errorCode;
    private bool _isBusy;
    private ServerItemViewModel? _selectedServer;
    private DateTimeOffset _lastSpeedSampleAt;
    private bool _hasSpeedSamples;
    private bool _runtimeHealthSupported = true;
    private bool _runtimeHealthEnabled;
    private bool? _runtimeHealthHealthy;
    private int _runtimeHealthFailures;
    private int _runtimeHealthThreshold;
    private DateTimeOffset? _runtimeHealthCheckedAt;
    private CancellationTokenSource? _operationCts;
    private CancellationTokenSource? _pollingCts;
    private Task? _pollingTask;
    private EventPipeService? _events;
    private int _disconnectGeneration;
    private bool _serversEventRefreshPending;

    public DashboardViewModel(
        IpcService ipc,
        ServersViewModel servers,
        ProgramsViewModel programs,
        LogsViewModel logs,
        SettingsService settings,
        TrayService tray)
    {
        _ipc = ipc;
        _servers = servers;
        _programs = programs;
        _logs = logs;
        _settings = settings;
        _tray = tray;

        ConnectCommand = new AsyncRelayCommand(ConnectAsync, CanConnect);
        ConnectBestCommand = new AsyncRelayCommand(ConnectBestAsync, () => !IsBusy);
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => State != TunnelState.Disconnected);
        ReconnectCommand = new AsyncRelayCommand(ReconnectAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(SelectedServerId));
        RefreshCommand = new AsyncRelayCommand((CancellationToken token) => RefreshAllAsync(token), () => !IsBusy);
        CancelCommand = new RelayCommand(Cancel);
        RestoreWindowCommand = new RelayCommand(() => _tray.RestoreWindow());
        QuitCommand = new RelayCommand(() => _tray.Quit());
        OpenServersCommand = new RelayCommand(() => NavigationRequested?.Invoke(this, AppSection.Servers));
        OpenProfilesCommand = new RelayCommand(() => NavigationRequested?.Invoke(this, AppSection.Programs));

        _servers.ActiveServerRequested += (_, server) => SetActiveServer(server);
        _servers.ServersRefreshed += (_, _) => EnsureActiveServer();

        _mode = _settings.Current.ConnectionMode;
        _selectedServerId = _settings.Current.ActiveServerId ?? string.Empty;
        _servers.ConnectionMode = _mode;
        _servers.ActiveServerId = _selectedServerId;
    }

    public IAsyncRelayCommand ConnectCommand { get; }

    public IAsyncRelayCommand ConnectBestCommand { get; }

    public IAsyncRelayCommand DisconnectCommand { get; }

    public IAsyncRelayCommand ReconnectCommand { get; }

    public IAsyncRelayCommand RefreshCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IRelayCommand RestoreWindowCommand { get; }

    public IRelayCommand QuitCommand { get; }

    public IRelayCommand OpenServersCommand { get; }

    public IRelayCommand OpenProfilesCommand { get; }

    public ObservableCollection<VpnConnectionMode> ModeOptions { get; } = [VpnConnectionMode.Tunnel, VpnConnectionMode.SystemProxy];

    /// <summary>Серверы для быстрого выбора на главной (обновляется при обновлении списка серверов).</summary>
    public ObservableCollection<ServerItemViewModel> AvailableServers { get; } = [];

    /// <summary>Выбранный на главной сервер; синхронизирован с SelectedServerId.</summary>
    public ServerItemViewModel? SelectedServer
    {
        get => _selectedServer;
        set
        {
            if (SetProperty(ref _selectedServer, value) && value is not null)
            {
                SelectedServerId = value.Id;
            }
        }
    }

    /// <summary>Замеры скорости для мини-графика за последние 60 секунд.</summary>
    public ObservableCollection<SpeedPoint> SpeedSamples { get; } = [];

    public bool HasSpeedSamples => _hasSpeedSamples;

    public bool NoSpeedSamples => !_hasSpeedSamples;

    public TunnelState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(IsConnected));
                OnPropertyChanged(nameof(ShowConnectAction));
                OnPropertyChanged(nameof(ShowDisconnectAction));
                NotifyCommandsChanged();
            }
        }
    }

    public string StateText => _loc.T(StateKey(State));

    public bool IsConnected => State == TunnelState.Connected;

    public bool ShowConnectAction => State is TunnelState.Disconnected or TunnelState.Failed;

    public bool ShowDisconnectAction => !ShowConnectAction;

    public VpnConnectionMode Mode
    {
        get => _mode;
        set
        {
            if (SetProperty(ref _mode, value))
            {
                _servers.ConnectionMode = value;
                _settings.Current.ConnectionMode = value;
                _ = SaveSettingsAndServiceModeAsync(value);
                OnPropertyChanged(nameof(ModeText));
            }
        }
    }

    public string ModeText => Mode == VpnConnectionMode.Tunnel ? _loc.T("Tunnel") : _loc.T("SystemProxy");

    public string SelectedServerId
    {
        get => _selectedServerId;
        set
        {
            var normalized = value ?? string.Empty;
            if (!SetProperty(ref _selectedServerId, normalized))
            {
                return;
            }

            if (!string.Equals(_settings.Current.ActiveServerId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                _settings.Current.ActiveServerId = normalized;
                _ = _settings.SaveAsync();
            }

            // SelectedServerId — это активный (подключаемый) сервер, а не строка, выбранная
            // пользователем в списке вкладки «Серверы». Не перетираем выбор в списке.
            _servers.ActiveServerId = normalized;
            SyncSelectedServerFromId();
            OnPropertyChanged(nameof(ActiveServerName));
            OnPropertyChanged(nameof(DisplayServerName));
            OnPropertyChanged(nameof(ActiveServerFlag));
            ConnectCommand.NotifyCanExecuteChanged();
            ReconnectCommand.NotifyCanExecuteChanged();
        }
    }

    public string CurrentServerName
    {
        get => _currentServerName;
        private set
        {
            if (SetProperty(ref _currentServerName, IpcService.Sanitize(value) ?? string.Empty))
            {
                OnPropertyChanged(nameof(DisplayServerName));
            }
        }
    }

    public string ActiveServerName
    {
        get
        {
            var server = _servers.Servers.FirstOrDefault(candidate => string.Equals(candidate.Id, SelectedServerId, StringComparison.OrdinalIgnoreCase));
            return IpcService.Sanitize(server?.DisplayName) ?? string.Empty;
        }
    }

    public string DisplayServerName => string.IsNullOrWhiteSpace(CurrentServerName) ? ActiveServerName : CurrentServerName;

    public string ActiveServerFlag
    {
        get
        {
            var server = _servers.Servers.FirstOrDefault(candidate => string.Equals(candidate.Id, SelectedServerId, StringComparison.OrdinalIgnoreCase));
            return CountryFlags.GetFlag(server?.Country ?? Country);
        }
    }

    public string? Country
    {
        get => _country;
        private set => SetProperty(ref _country, IpcService.Sanitize(value));
    }

    public int? PingMs
    {
        get => _pingMs;
        private set
        {
            if (SetProperty(ref _pingMs, value))
            {
                OnPropertyChanged(nameof(PingText));
            }
        }
    }

    public string PingText => PingMs is null ? "—" : $"{PingMs} ms";

    public double DownloadKbps
    {
        get => _downloadKbps;
        private set
        {
            if (SetProperty(ref _downloadKbps, value))
            {
                OnPropertyChanged(nameof(DownloadText));
                OnPropertyChanged(nameof(SpeedText));
            }
        }
    }

    public double UploadKbps
    {
        get => _uploadKbps;
        private set
        {
            if (SetProperty(ref _uploadKbps, value))
            {
                OnPropertyChanged(nameof(UploadText));
                OnPropertyChanged(nameof(SpeedText));
            }
        }
    }

    public string DownloadText => Formatting.FormatKbps(DownloadKbps);

    public string UploadText => Formatting.FormatKbps(UploadKbps);

    public string SpeedText => $"↓ {DownloadText}  ↑ {UploadText}";

    public long SessionDownloadBytes
    {
        get => _sessionDownloadBytes;
        private set
        {
            if (SetProperty(ref _sessionDownloadBytes, value))
            {
                OnPropertyChanged(nameof(SessionTrafficText));
                OnPropertyChanged(nameof(SessionDownloadedText));
            }
        }
    }

    public long SessionUploadBytes
    {
        get => _sessionUploadBytes;
        private set
        {
            if (SetProperty(ref _sessionUploadBytes, value))
            {
                OnPropertyChanged(nameof(SessionTrafficText));
                OnPropertyChanged(nameof(SessionUploadedText));
            }
        }
    }

    public string SessionDownloadedText => Formatting.FormatBytes(SessionDownloadBytes);

    public string SessionUploadedText => Formatting.FormatBytes(SessionUploadBytes);

    public string SessionTrafficText => $"↓ {SessionDownloadedText}  ↑ {SessionUploadedText}";

    public DateTimeOffset? ConnectedAt
    {
        get => _connectedAt;
        private set
        {
            if (SetProperty(ref _connectedAt, value))
            {
                OnPropertyChanged(nameof(SessionDurationText));
            }
        }
    }

    public string SessionDurationText
    {
        get
        {
            if (ConnectedAt is null || State != TunnelState.Connected)
            {
                return "—";
            }

            return Formatting.FormatDuration(DateTimeOffset.UtcNow - ConnectedAt.Value.ToUniversalTime());
        }
    }

    public string? ErrorCode
    {
        get => _errorCode;
        private set => SetProperty(ref _errorCode, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                NotifyCommandsChanged();
            }
        }
    }

    public void SetStatusMessage(string message)
    {
        SetStatus(message, InfoBarSeverity.Error);
    }

    // Connect Best настройки (сохраняются локально per-user, режим передаётся в IPC).
    public string? ConnectBestProtocol
    {
        get => _settings.Current.ConnectBest.Protocol;
        set
        {
            _settings.Current.ConnectBest.Protocol = string.IsNullOrWhiteSpace(value) ? null : value;
            OnPropertyChanged();
            _ = _settings.SaveAsync();
        }
    }

    public string? ConnectBestCountry
    {
        get => _settings.Current.ConnectBest.Country;
        set
        {
            _settings.Current.ConnectBest.Country = string.IsNullOrWhiteSpace(value) ? null : value;
            OnPropertyChanged();
            _ = _settings.SaveAsync();
        }
    }

    public bool ConnectBestFavoritesOnly
    {
        get => _settings.Current.ConnectBest.FavoritesOnly;
        set
        {
            _settings.Current.ConnectBest.FavoritesOnly = value;
            OnPropertyChanged();
            _ = _settings.SaveAsync();
        }
    }

    public string? ConnectBestSourceId
    {
        get => _settings.Current.ConnectBest.SourceId;
        set
        {
            _settings.Current.ConnectBest.SourceId = string.IsNullOrWhiteSpace(value) ? null : value;
            OnPropertyChanged();
            _ = _settings.SaveAsync();
        }
    }

    public bool ConnectBestCheckServers
    {
        get => _settings.Current.ConnectBest.CheckServers;
        set
        {
            _settings.Current.ConnectBest.CheckServers = value;
            OnPropertyChanged();
            _ = _settings.SaveAsync();
        }
    }

    public event EventHandler? ServersUpdated;

    public event EventHandler? SourceUpdated;

    public event EventHandler? RulesUpdated;

    public event EventHandler<string>? LogReceived;

    /// <summary>Запрос перехода на другую вкладку из главной (например, «Все серверы»).</summary>
    public event EventHandler<AppSection>? NavigationRequested;

    public static string StateKey(TunnelState state) => state switch
    {
        TunnelState.Disconnected => "StateDisconnected",
        TunnelState.Checking => "StateChecking",
        TunnelState.Connecting => "StateConnecting",
        TunnelState.Connected => "StateConnected",
        TunnelState.Reconnecting => "StateReconnecting",
        TunnelState.Disconnecting => "StateDisconnecting",
        TunnelState.Failed => "StateFailed",
        _ => "StateDisconnected",
    };

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await RefreshAllAsync(cancellationToken).ConfigureAwait(true);
        await RefreshRuntimeHealthAsync(cancellationToken).ConfigureAwait(true);

        try
        {
            await _ipc.SendAsync(IpcCommands.SetConnectionMode, _mode.ToString(), cancellationToken).ConfigureAwait(true);
        }
        catch
        {
            // Сервис может быть временно недоступен; polling продолжит.
        }

        _events = new EventPipeService(OnEventAsync, Ipc.EventPipeName);
        _events.Start();

        _pollingCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _pollingTask = Task.Run(() => PollingLoopAsync(_pollingCts.Token), CancellationToken.None);
    }

    private void EnsureActiveServer()
    {
        SyncAvailableServers();
        if (_servers.Servers.Count == 0)
        {
            return;
        }

        var active = _servers.Servers.FirstOrDefault(candidate => string.Equals(candidate.Id, SelectedServerId, StringComparison.OrdinalIgnoreCase))
            ?? _servers.Servers.FirstOrDefault();
        if (active is not null)
        {
            SelectedServerId = active.Id;
            _servers.ActiveServerId = active.Id;
        }

        SyncSelectedServerFromId();
        OnPropertyChanged(nameof(ActiveServerName));
        OnPropertyChanged(nameof(DisplayServerName));
        OnPropertyChanged(nameof(ActiveServerFlag));
    }

    /// <summary>Сколько серверов показывать в быстром выборе на главной (полный список — на странице «Серверы»).</summary>
    public const int QuickServerLimit = 100;

    private void SyncAvailableServers()
    {
        var selectedId = SelectedServerId;
        var selected = _servers.Servers.FirstOrDefault(candidate => string.Equals(candidate.Id, selectedId, StringComparison.OrdinalIgnoreCase));

        // Список серверов может содержать десятки тысяч записей: в ComboBox берём только избранные,
        // рабочие и самые быстрые, иначе открытие выпадающего списка блокирует UI.
        var quick = _servers.Servers
            .OrderByDescending(static server => server.IsFavorite)
            .ThenBy(static server => server.IsWorking ? 0 : server.IsFailed ? 2 : 1)
            .ThenBy(static server => server.LatencyMs ?? int.MaxValue)
            .ThenBy(static server => server.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(QuickServerLimit)
            .ToList();

        if (selected is not null && !quick.Any(candidate => string.Equals(candidate.Id, selected.Id, StringComparison.OrdinalIgnoreCase)))
        {
            quick.Insert(0, selected);
        }

        AvailableServers.Clear();
        foreach (var server in quick)
        {
            AvailableServers.Add(server);
        }

        if (!string.IsNullOrEmpty(selectedId))
        {
            SyncSelectedServerFromId();
        }
    }

    private void SyncSelectedServerFromId()
    {
        var match = AvailableServers.FirstOrDefault(candidate => string.Equals(candidate.Id, SelectedServerId, StringComparison.OrdinalIgnoreCase))
            ?? _servers.Servers.FirstOrDefault(candidate => string.Equals(candidate.Id, SelectedServerId, StringComparison.OrdinalIgnoreCase));
        if (!ReferenceEquals(_selectedServer, match))
        {
            _selectedServer = match;
            OnPropertyChanged(nameof(SelectedServer));
        }
    }

    private void SetActiveServer(ServerItemViewModel server)
    {
        ArgumentNullException.ThrowIfNull(server);
        SelectedServerId = server.Id;
    }

    /// <summary>Уведомляет главную об изменении выбранного профиля раздельного туннелирования.</summary>
    public void NotifyProfileChanged()
    {
        OnPropertyChanged(nameof(ProfileName));
        OnPropertyChanged(nameof(ActiveProfileTitle));
        OnPropertyChanged(nameof(ActiveProfileStatsText));
        OnPropertyChanged(nameof(ActiveProfileStateText));
        OnPropertyChanged(nameof(HasActiveProfile));
    }

    public string ActiveProfileTitle => string.IsNullOrWhiteSpace(ProfileName) ? _loc.T("ActiveProfileNone") : ProfileName!;

    public bool HasActiveProfile => !string.IsNullOrWhiteSpace(ProfileName);

    public string ActiveProfileStateText => _programs.IsEnabled ? _loc.T("SplitEnabled") : _loc.T("SplitDisabled");

    public string ActiveProfileStatsText => _programs.SelectedProfile is { } profile
        ? _loc.T("ProfileStats", profile.Apps.Count, profile.Domains.Count, profile.IpCidrs.Count)
        : _loc.T("ProfileStats", 0, 0, 0);

    /// <summary>Добавляет замер скорости с троттлингом ~1 с и окном 60 с.</summary>
    public void RecordSpeedSample(DateTimeOffset timestamp, double downloadKbps, double uploadKbps)
    {
        if (State != TunnelState.Connected)
        {
            return;
        }

        if (_hasSpeedSamples && timestamp - _lastSpeedSampleAt < SpeedSampleInterval)
        {
            return;
        }

        _lastSpeedSampleAt = timestamp;
        _hasSpeedSamples = true;
        SpeedSamples.Add(new SpeedPoint(timestamp, downloadKbps, uploadKbps));
        var cutoff = timestamp - SpeedChartWindow;
        while (SpeedSamples.Count > 1 && SpeedSamples[0].Timestamp < cutoff)
        {
            SpeedSamples.RemoveAt(0);
        }

        OnPropertyChanged(nameof(HasSpeedSamples));
        OnPropertyChanged(nameof(NoSpeedSamples));
    }

    public void ClearSpeedSamples()
    {
        SpeedSamples.Clear();
        _hasSpeedSamples = false;
        _lastSpeedSampleAt = default;
        OnPropertyChanged(nameof(HasSpeedSamples));
        OnPropertyChanged(nameof(NoSpeedSamples));
    }

    public async Task RefreshAllAsync(CancellationToken cancellationToken = default)
    {
        await RestoreStatusAsync(cancellationToken).ConfigureAwait(true);
        await _servers.RefreshAsync().ConfigureAwait(true);
        await _programs.RefreshAsync().ConfigureAwait(true);
    }

    public async Task RestoreStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var status = await _ipc.GetStatusAsync(cancellationToken).ConfigureAwait(true);
            if (status is not null)
            {
                ApplyStatus(status);
            }

            ClearStatus();
            ErrorCode = null;
        }
        catch (Exception ex)
        {
            SetStatus(_loc.T("NoService"), InfoBarSeverity.Error);
            ErrorCode = ex is IpcException ipc ? ipc.ErrorCode : nameof(TunnelFailureKind.Internal);
            _ = ex;
        }
    }

    private async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        var serverId = SelectedServerId;
        if (string.IsNullOrWhiteSpace(serverId))
        {
            SetStatus(_loc.T("ErrorServerNotFound"), InfoBarSeverity.Warning);
            return;
        }

        await RunAsync(async token =>
        {
            var status = await _ipc.SendAsync<ConnectionStatus>(
                IpcCommands.ConnectServer,
                new ConnectRequest { ServerId = serverId, Mode = Mode },
                token,
                ConnectTimeout).ConfigureAwait(true);
            if (status is not null)
            {
                ApplyStatus(status);
            }
        }, cancellationToken).ConfigureAwait(true);
    }

    private async Task ConnectBestAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync(async token =>
        {
            var preferences = _settings.Current.ConnectBest;
            var status = await _ipc.SendAsync<ConnectionStatus>(
                IpcCommands.ConnectBest,
                new ConnectBestRequest
                {
                    Protocol = string.IsNullOrWhiteSpace(preferences.Protocol) ? null : preferences.Protocol,
                    Country = string.IsNullOrWhiteSpace(preferences.Country) ? null : preferences.Country.Trim(),
                    FavoritesOnly = preferences.FavoritesOnly,
                    SourceId = string.IsNullOrWhiteSpace(preferences.SourceId) ? null : preferences.SourceId,
                    CheckServers = preferences.CheckServers,
                    Mode = Mode,
                },
                token,
                ConnectTimeout).ConfigureAwait(true);
            if (status is not null)
            {
                ApplyStatus(status);
            }
        }, cancellationToken).ConfigureAwait(true);
    }

    private async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        // Disconnect must not wait behind an in-flight connect/health operation or a busy flag.
        Interlocked.Increment(ref _disconnectGeneration);
        _operationCts?.Cancel();
        State = TunnelState.Disconnecting;
        ClearStatus();
        ErrorCode = null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DisconnectTimeout);
        try
        {
            var status = await _ipc.SendAsync<ConnectionStatus>(
                IpcCommands.Disconnect,
                cancellationToken: timeoutCts.Token,
                timeout: DisconnectTimeout).ConfigureAwait(true);
            if (status is not null)
            {
                ApplyStatus(status);
            }
        }
        catch (Exception ex) when ((ex is OperationCanceledException or TimeoutException) && !cancellationToken.IsCancellationRequested)
        {
            ErrorCode = nameof(TunnelFailureKind.Canceled);
            SetStatus(_loc.T("DisconnectPending"), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            ApplyException(ex);
        }
    }

    private async Task ReconnectAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync(async token =>
        {
            var status = await _ipc.SendAsync<ConnectionStatus>(
                IpcCommands.Reconnect,
                cancellationToken: token,
                timeout: ConnectTimeout).ConfigureAwait(true);
            if (status is not null)
            {
                ApplyStatus(status);
            }
        }, cancellationToken).ConfigureAwait(true);
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        _operationCts?.Cancel();
        _operationCts?.Dispose();
        _operationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _operationCts.Token;
        var disconnectGeneration = Volatile.Read(ref _disconnectGeneration);
        IsBusy = true;
        ClearStatus();
        ErrorCode = null;
        try
        {
            await operation(token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (Volatile.Read(ref _disconnectGeneration) == disconnectGeneration)
            {
                SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
                ErrorCode = nameof(TunnelFailureKind.Canceled);
            }
        }
        catch (TimeoutException)
        {
            if (Volatile.Read(ref _disconnectGeneration) == disconnectGeneration)
            {
                SetStatus(_loc.T("OperationTimedOut"), InfoBarSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disconnectGeneration) == disconnectGeneration)
            {
                ApplyException(ex);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void ApplyException(Exception exception)
    {
        if (exception is IpcException ipc)
        {
            ErrorCode = ipc.ErrorCode;
            if (string.Equals(ipc.ErrorCode, nameof(TunnelFailureKind.Canceled), StringComparison.OrdinalIgnoreCase))
            {
                SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
                return;
            }

            SetStatus(FriendlyError(ipc.ErrorCode, ipc.Message), InfoBarSeverity.Error);
        }
        else if (exception is OperationCanceledException)
        {
            ErrorCode = nameof(TunnelFailureKind.Canceled);
            SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
            return;
        }
        else if (exception is TimeoutException)
        {
            SetStatus(_loc.T("OperationTimedOut"), InfoBarSeverity.Warning);
            return;
        }
        else
        {
            ErrorCode = nameof(TunnelFailureKind.Internal);
            SetStatus(_loc.T("OperationFailed") + " " + (IpcService.Sanitize(exception.Message) ?? string.Empty), InfoBarSeverity.Error);
        }
    }

    public void ApplyStatus(ConnectionStatus status)
    {
        // While a disconnect is in flight, stale events from the canceled connect/traffic pipeline
        // must not flip the UI back to an active state.
        if (State == TunnelState.Disconnecting
            && status.State is TunnelState.Connected or TunnelState.Checking or TunnelState.Connecting or TunnelState.Reconnecting)
        {
            return;
        }

        var previousState = State;
        var previousConnectedAt = ConnectedAt;
        State = status.State;
        if (status.State == TunnelState.Connected)
        {
            if (previousState != TunnelState.Connected || previousConnectedAt != status.ConnectedAt)
            {
                ClearSpeedSamples();
            }
        }
        else if (HasSpeedSamples)
        {
            ClearSpeedSamples();
        }

        if (_mode != status.Mode)
        {
            _mode = status.Mode;
            _servers.ConnectionMode = status.Mode;
            _settings.Current.ConnectionMode = status.Mode;
            OnPropertyChanged(nameof(Mode));
            OnPropertyChanged(nameof(ModeText));
        }

        CurrentServerName = status.ServerName ?? string.Empty;
        Country = status.Country;
        PingMs = status.State == TunnelState.Connected ? status.PingMs : null;
        DownloadKbps = status.DownloadKbps;
        UploadKbps = status.UploadKbps;
        SessionDownloadBytes = status.SessionDownloadBytes;
        SessionUploadBytes = status.SessionUploadBytes;
        ConnectedAt = status.ConnectedAt;
        if (_killSwitch != status.KillSwitch)
        {
            _killSwitch = status.KillSwitch;
            OnPropertyChanged(nameof(KillSwitch));
        }

        if (status.State == TunnelState.Connected)
        {
            RecordSpeedSample(DateTimeOffset.UtcNow, DownloadKbps, UploadKbps);
        }

        if (status.State == TunnelState.Failed)
        {
            ErrorCode = status.ErrorCode;
            SetStatus(FriendlyError(status.ErrorCode, status.ErrorMessage), InfoBarSeverity.Error);
        }
        else if (status.State == TunnelState.Connected)
        {
            ErrorCode = null;
            ClearStatus();
        }
        else if (status.State == TunnelState.Disconnected && previousState != TunnelState.Disconnected)
        {
            ErrorCode = null;
            ClearStatus();
        }

        if (!string.IsNullOrWhiteSpace(status.ServerId)
            && !string.Equals(_selectedServerId, status.ServerId, StringComparison.OrdinalIgnoreCase))
        {
            _selectedServerId = status.ServerId;
            _servers.ActiveServerId = status.ServerId;
            if (!string.Equals(_settings.Current.ActiveServerId, status.ServerId, StringComparison.OrdinalIgnoreCase))
            {
                _settings.Current.ActiveServerId = status.ServerId;
                _ = _settings.SaveAsync();
            }

            SyncSelectedServerFromId();
            OnPropertyChanged(nameof(SelectedServerId));
            OnPropertyChanged(nameof(ActiveServerName));
            OnPropertyChanged(nameof(DisplayServerName));
            OnPropertyChanged(nameof(ActiveServerFlag));
            ConnectCommand.NotifyCanExecuteChanged();
            ReconnectCommand.NotifyCanExecuteChanged();
        }

        OnPropertyChanged(nameof(ProfileName));
        OnPropertyChanged(nameof(ActiveProfileTitle));
        OnPropertyChanged(nameof(ActiveProfileStatsText));
        OnPropertyChanged(nameof(ActiveProfileStateText));
        OnPropertyChanged(nameof(HasActiveProfile));
        OnPropertyChanged(nameof(KillSwitch));
    }

    /// <summary>
    /// Traffic telemetry events only update live speed/session counters for the active session;
    /// they never change the connection state, so a late sample cannot revert Disconnect.
    /// </summary>
    private void ApplyTraffic(ConnectionStatus status)
    {
        if (State != TunnelState.Connected || status.State != TunnelState.Connected)
        {
            return;
        }

        if (ConnectedAt is not null && status.ConnectedAt is not null && status.ConnectedAt != ConnectedAt)
        {
            return;
        }

        DownloadKbps = status.DownloadKbps;
        UploadKbps = status.UploadKbps;
        SessionDownloadBytes = status.SessionDownloadBytes;
        SessionUploadBytes = status.SessionUploadBytes;
        RecordSpeedSample(DateTimeOffset.UtcNow, DownloadKbps, UploadKbps);
    }

    public string? ProfileName => _statusProfileName ?? _programs.SelectedProfile?.Name;

    private string? _statusProfileName;

    public bool KillSwitch => _killSwitch;

    public bool RuntimeHealthSupported => _runtimeHealthSupported;

    public bool RuntimeHealthEnabled => _runtimeHealthEnabled;

    public bool? RuntimeHealthHealthy => _runtimeHealthHealthy;

    public bool HealthIsActive => _runtimeHealthSupported && _runtimeHealthEnabled;

    public bool HealthIsHealthy => HealthIsActive && _runtimeHealthHealthy == true;

    public bool HealthIsFailing => HealthIsActive && _runtimeHealthHealthy == false;

    public string HealthStatusText
    {
        get
        {
            if (!_runtimeHealthSupported)
            {
                return _loc.T("HealthUnavailable");
            }

            if (!_runtimeHealthEnabled)
            {
                return _loc.T("HealthDisabled");
            }

            if (_runtimeHealthHealthy == true)
            {
                return _loc.T("HealthOk");
            }

            return _runtimeHealthHealthy == false ? _loc.T("HealthFailing") : _loc.T("HealthUnknown");
        }
    }

    public string HealthDetailsText
    {
        get
        {
            if (!_runtimeHealthSupported || !_runtimeHealthEnabled)
            {
                return string.Empty;
            }

            var lastCheck = _runtimeHealthCheckedAt is null
                ? _loc.T("HealthNever")
                : _runtimeHealthCheckedAt.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
            return _loc.T("HealthFailures")
                + ": "
                + _runtimeHealthFailures.ToString(CultureInfo.CurrentCulture)
                + "/"
                + _runtimeHealthThreshold.ToString(CultureInfo.CurrentCulture)
                + "    "
                + _loc.T("HealthLastCheck")
                + ": "
                + lastCheck;
        }
    }

    private async Task RefreshRuntimeHealthAsync(CancellationToken cancellationToken = default)
    {
        RuntimeHealthState? state;
        try
        {
            state = await _ipc.SendAsync<RuntimeHealthState>(
                IpcCommands.GetRuntimeHealth,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IpcException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            await RunOnDispatcherAsync(MarkRuntimeHealthUnavailable).ConfigureAwait(false);
            return;
        }

        if (state is not null)
        {
            await RunOnDispatcherAsync(() => ApplyRuntimeHealthState(state)).ConfigureAwait(false);
        }
    }

    private void ApplyRuntimeHealthState(RuntimeHealthState state)
    {
        _runtimeHealthSupported = true;
        _runtimeHealthEnabled = state.Enabled;
        _runtimeHealthHealthy = state.LastProbeHealthy;
        _runtimeHealthFailures = state.ConsecutiveFailures;
        _runtimeHealthThreshold = state.FailureThreshold;
        _runtimeHealthCheckedAt = state.LastProbeAt;
        NotifyRuntimeHealthChanged();
    }

    private void MarkRuntimeHealthUnavailable()
    {
        if (!_runtimeHealthSupported)
        {
            return;
        }

        _runtimeHealthSupported = false;
        NotifyRuntimeHealthChanged();
    }

    private void NotifyRuntimeHealthChanged()
    {
        OnPropertyChanged(nameof(RuntimeHealthSupported));
        OnPropertyChanged(nameof(RuntimeHealthEnabled));
        OnPropertyChanged(nameof(RuntimeHealthHealthy));
        OnPropertyChanged(nameof(HealthIsActive));
        OnPropertyChanged(nameof(HealthIsHealthy));
        OnPropertyChanged(nameof(HealthIsFailing));
        OnPropertyChanged(nameof(HealthStatusText));
        OnPropertyChanged(nameof(HealthDetailsText));
    }

    private static async Task RunOnDispatcherAsync(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        await dispatcher.InvokeAsync(action).Task.ConfigureAwait(false);
    }

    private async Task OnEventAsync(IpcEvent ipcEvent)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            await HandleEventOnCurrentThreadAsync(ipcEvent).ConfigureAwait(false);
            return;
        }

        await dispatcher.InvokeAsync(() => HandleEventOnCurrentThreadAsync(ipcEvent)).Task.Unwrap().ConfigureAwait(false);
    }

    private async Task HandleEventOnCurrentThreadAsync(IpcEvent ipcEvent)
    {
        try
        {
            if (ipcEvent.Type == IpcEvents.StatusChanged)
            {
                var status = ipcEvent.Payload.Deserialize<ConnectionStatus>(IpcService.SerializerOptions);
                if (status is not null)
                {
                    _statusProfileName = status.ProfileName;
                    ApplyStatus(status);
                }
            }
            else if (ipcEvent.Type == IpcEvents.Traffic)
            {
                var status = ipcEvent.Payload.Deserialize<ConnectionStatus>(IpcService.SerializerOptions);
                if (status is not null)
                {
                    ApplyTraffic(status);
                }
            }
            else if (ipcEvent.Type == IpcEvents.ServersUpdated)
            {
                // Не ждём полный ListServers здесь: событие читается последовательно, и
                // многосекундный (13 с) запрос задержал бы все StatusChanged/Traffic события.
                ScheduleServersRefreshFromEvent();
                ServersUpdated?.Invoke(this, EventArgs.Empty);
            }
            else if (ipcEvent.Type == IpcEvents.ServersChecked)
            {
                // One finished auto-check batch: update the rows in place and re-sort them
                // (failed servers sink to the bottom) without a full 34k-row IPC reload.
                var results = ipcEvent.Payload.Deserialize<List<CheckResult>>(IpcService.SerializerOptions);
                if (results is { Count: > 0 })
                {
                    _servers.ApplyBackgroundChecks(results);
                }
            }
            else if (ipcEvent.Type == IpcEvents.ServersRemoved)
            {
                // Failed servers deleted by the auto-checker are dropped from the loaded list
                // without waiting for a full reload.
                var removedIds = ipcEvent.Payload.Deserialize<List<string>>(IpcService.SerializerOptions);
                if (removedIds is { Count: > 0 })
                {
                    _servers.RemoveServers(removedIds);
                }
            }
            else if (ipcEvent.Type == IpcEvents.SourceUpdated)
            {
                SourceUpdated?.Invoke(this, EventArgs.Empty);
            }
            else if (ipcEvent.Type == IpcEvents.RulesUpdated)
            {
                await _programs.RefreshAsync().ConfigureAwait(true);
                RulesUpdated?.Invoke(this, EventArgs.Empty);
            }
            else if (ipcEvent.Type == IpcEvents.Failover)
            {
                var sanitized = ExtractSafeText(ipcEvent.Payload);
                if (!string.IsNullOrWhiteSpace(sanitized))
                {
                    LogReceived?.Invoke(this, sanitized);
                    SetStatus(sanitized, InfoBarSeverity.Warning);
                }

                ScheduleServersRefreshFromEvent();
                ServersUpdated?.Invoke(this, EventArgs.Empty);
            }
            else if (ipcEvent.Type == IpcEvents.Health)
            {
                var sanitized = ExtractSafeText(ipcEvent.Payload);
                if (!string.IsNullOrWhiteSpace(sanitized))
                {
                    LogReceived?.Invoke(this, sanitized);
                }

                await RefreshRuntimeHealthAsync().ConfigureAwait(true);
            }
            else if (ipcEvent.Type == IpcEvents.Error)
            {
                var sanitized = ExtractSafeText(ipcEvent.Payload);
                if (!string.IsNullOrWhiteSpace(sanitized))
                {
                    SetStatus(sanitized, InfoBarSeverity.Error);
                }
            }
            else if (ipcEvent.Type == IpcEvents.Log)
            {
                var sanitized = ExtractSafeText(ipcEvent.Payload);
                if (!string.IsNullOrWhiteSpace(sanitized))
                {
                    LogReceived?.Invoke(this, sanitized);
                }
            }
        }
        catch (JsonException)
        {
            // Некорректное событие не должно ломать polling fallback.
        }
    }

    private void ScheduleServersRefreshFromEvent()
    {
        if (_serversEventRefreshPending)
        {
            return;
        }

        _serversEventRefreshPending = true;
        _ = RefreshServersFromEventAsync();
    }

    private async Task RefreshServersFromEventAsync()
    {
        try
        {
            // Событие сервиса приходит и после локальных действий (проверка, избранное,
            // импорт). Даём локальному обновлению завершиться и не перетираем список
            // повторным полным запросом, если он уже применён.
            await Task.Delay(ServersEventRefreshDelay).ConfigureAwait(true);
            if (_servers.IsBusy
                || _servers.WasLocallyUpdatedRecently(LocalServerUpdateWindow)
                || _servers.WasUserActiveRecently(TimeSpan.FromSeconds(8)))
            {
                return;
            }

            await _servers.RefreshFromBackgroundAsync().ConfigureAwait(true);
        }
        catch (Exception)
        {
            // Сбой фонового обновления не должен ронять приложение;
            // ошибку покажет ручное обновление списка.
        }
        finally
        {
            _serversEventRefreshPending = false;
        }
    }

    private static string ExtractSafeText(JsonElement payload)
    {
        var raw = payload.ValueKind switch
        {
            JsonValueKind.String => payload.GetString(),
            JsonValueKind.Object when payload.TryGetProperty("message", out var message) => message.GetString(),
            JsonValueKind.Object when payload.TryGetProperty("Message", out var message) => message.GetString(),
            JsonValueKind.Object when payload.TryGetProperty("errorMessage", out var message) => message.GetString(),
            _ => payload.ToString(),
        };
        return IpcService.Sanitize(raw) ?? string.Empty;
    }

    private async Task PollingLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
                var status = await _ipc.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                if (status is not null)
                {
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    if (dispatcher is null)
                    {
                        ApplyStatus(status);
                    }
                    else
                    {
                        await dispatcher.InvokeAsync(() =>
                        {
                            _statusProfileName = status.ProfileName;
                            ApplyStatus(status);
                        });
                    }
                }

                await RefreshRuntimeHealthAsync(cancellationToken).ConfigureAwait(false);
                OnPropertyChangedOnDispatcher(nameof(SessionDurationText));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Polling fallback: сервис может быть недоступен; UI остаётся живым.
            }
        }
    }

    private void OnPropertyChangedOnDispatcher(string propertyName)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            OnPropertyChanged(propertyName);
        }
        else
        {
            _ = dispatcher.InvokeAsync(() => OnPropertyChanged(propertyName));
        }
    }

    private async Task SaveSettingsAndServiceModeAsync(VpnConnectionMode mode)
    {
        try
        {
            await _settings.SaveAsync().ConfigureAwait(false);
            await _ipc.SendAsync(IpcCommands.SetConnectionMode, mode.ToString(), CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Локальная настройка сохранена; сервис может быть временно недоступен.
        }
    }

    public static string FriendlyError(string? errorCode, string? errorMessage)
    {
        var loc = LocalizationService.Instance;
        var key = errorCode switch
        {
            nameof(TunnelFailureKind.AdminRequired) => "ErrorAdminRequired",
            nameof(TunnelFailureKind.CoreMissing) => "ErrorCoreMissing",
            nameof(TunnelFailureKind.WintunMissing) => "ErrorWintunMissing",
            nameof(TunnelFailureKind.Conflict) => "ErrorConflict",
            nameof(TunnelFailureKind.ServerNotFound) => "ErrorServerNotFound",
            nameof(TunnelFailureKind.ServerCheckFailed) => "ErrorServerCheckFailed",
            nameof(TunnelFailureKind.InvalidConfig) => "ErrorInvalidConfig",
            nameof(TunnelFailureKind.CoreStartFailed) => "ErrorCoreStartFailed",
            nameof(TunnelFailureKind.VerificationFailed) => "ErrorVerificationFailed",
            nameof(TunnelFailureKind.Unauthorized) => "ErrorUnauthorized",
            nameof(TunnelFailureKind.Unsupported) => "ErrorUnsupported",
            nameof(TunnelFailureKind.RouteOrDnsFailed) => "ErrorRouteOrDnsFailed",
            nameof(TunnelFailureKind.InvalidRequest) => "ErrorInvalidRequest",
            nameof(TunnelFailureKind.Canceled) => "ErrorCanceled",
            nameof(TunnelFailureKind.Canceled) + "Operation" => "OperationCanceled",
            nameof(TunnelFailureKind.Internal) => "ErrorInternal",
            _ => "OperationFailed",
        };

        var localized = loc.T(key);
        var sanitized = IpcService.Sanitize(errorMessage);
        return string.IsNullOrWhiteSpace(sanitized) ? localized : localized + " " + sanitized;
    }

    private bool CanConnect()
    {
        return !IsBusy && !string.IsNullOrWhiteSpace(SelectedServerId);
    }

    private void NotifyCommandsChanged()
    {
        ConnectCommand.NotifyCanExecuteChanged();
        ConnectBestCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        ReconnectCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private void Cancel()
    {
        _operationCts?.Cancel();
    }

    protected override void OnLanguageChanged()
    {
        NotifyProfileChanged();
    }

    public override async ValueTask DisposeAsync()
    {
        Cancel();
        _operationCts?.Dispose();
        _operationCts = null;

        if (_pollingCts is not null)
        {
            await _pollingCts.CancelAsync().ConfigureAwait(false);
            _pollingCts.Dispose();
            _pollingCts = null;
        }

        if (_pollingTask is not null)
        {
            try
            {
                await _pollingTask.ConfigureAwait(false);
            }
            catch
            {
                // Shutdown.
            }

            _pollingTask = null;
        }

        if (_events is not null)
        {
            await _events.DisposeAsync().ConfigureAwait(false);
            _events = null;
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }
}
