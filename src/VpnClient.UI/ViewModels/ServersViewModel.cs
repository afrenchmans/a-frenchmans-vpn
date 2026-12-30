using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.UI.Collections;
using VpnClient.UI.Services;
using Wpf.Ui.Controls;

namespace VpnClient.UI.ViewModels;

public sealed class ServersViewModel : ViewModelBase
{
    // Interactive checks and connects include live probe processes and a failover window,
    // so the transport's 30-second default is far too short. "Check all" over the whole
    // catalogue is intentionally unbounded and is stopped with the Cancel button.
    private static readonly TimeSpan SingleCheckTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMinutes(5);

    private readonly IpcService _ipc;
    private readonly QrCodeService _qr;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private string _searchText = string.Empty;
    private string? _protocolFilter;
    private string? _countryFilter;
    private string? _sourceFilter;
    private bool _favoritesOnly;
    private ServerStatusFilter _statusFilter = ServerStatusFilter.Any;
    private ServerSortField _sortField = ServerSortField.Default;
    private bool _sortDescending;
    private ServerGroupField _groupField = ServerGroupField.None;
    private string _activeServerId = string.Empty;
    private ServerItemViewModel? _selectedServer;
    private DateTimeOffset _lastLocalUpdateAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastUserInteractionAt = DateTimeOffset.MinValue;
    private System.ComponentModel.ICollectionView? _groupedServers;
    private string _manualServerText = string.Empty;
    private bool _isBusy;
    private CancellationTokenSource? _operationCts;

    public ServersViewModel(IpcService ipc, QrCodeService qr)
    {
        _ipc = ipc;
        _qr = qr;
        _protocolFilter = _loc.T("AllProtocols");
        _countryFilter = _loc.T("AllCountries");
        _sourceFilter = _loc.T("AllSources");
        RebuildFilterOptions(ensureSelection: false);

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        CheckServerCommand = new AsyncRelayCommand(CheckSelectedAsync, () => SelectedServer is not null && !IsBusy);
        CheckAllServersCommand = new AsyncRelayCommand(CheckAllAsync, () => Servers.Count > 0 && !IsBusy);
        AddManualCommand = new AsyncRelayCommand(AddManualAsync, () => !string.IsNullOrWhiteSpace(ManualServerText) && !IsBusy);
        ImportClipboardCommand = new AsyncRelayCommand(ImportClipboardAsync, () => !IsBusy);
        ImportQrClipboardCommand = new AsyncRelayCommand(ImportQrClipboardAsync, () => !IsBusy);
        ImportQrFileCommand = new AsyncRelayCommand<string>(ImportQrFileAsync, _ => !IsBusy);
        RemoveSelectedCommand = new AsyncRelayCommand(RemoveSelectedAsync, () => SelectedServer is not null && !IsBusy);
        ToggleFavoriteCommand = new AsyncRelayCommand<ServerItemViewModel>(ToggleFavoriteAsync, _ => !IsBusy);
        ConnectServerCommand = new AsyncRelayCommand<ServerItemViewModel>(
            ConnectServerAsync,
            server => !IsBusy && (server ?? SelectedServer) is not null);
        ActivateSelectedCommand = new RelayCommand(
            ActivateSelectedServer,
            () => SelectedServer is not null && !IsSelectedServerActive);
        SelectBestServerCommand = new RelayCommand(SelectBestServer, () => FilteredServers.Count > 0);
        ResetFiltersCommand = new RelayCommand(ResetFilters, () => HasActiveFilters);
        CancelCommand = new RelayCommand(Cancel);
        ClearStatusCommand = new RelayCommand(ClearStatus);
    }

    public BulkObservableCollection<ServerItemViewModel> Servers { get; } = [];

    public BulkObservableCollection<ServerItemViewModel> FilteredServers { get; } = [];

    public ObservableCollection<string> ProtocolOptions { get; } = [];

    public ObservableCollection<string> CountryOptions { get; } = [];

    public ObservableCollection<string> SourceOptions { get; } = [];

    public IReadOnlyList<ServerSortField> SortFields { get; } = Enum.GetValues<ServerSortField>();

    public IReadOnlyList<ServerGroupField> GroupFields { get; } = Enum.GetValues<ServerGroupField>();

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand CheckServerCommand { get; }

    public IAsyncRelayCommand CheckAllServersCommand { get; }

    public IAsyncRelayCommand AddManualCommand { get; }

    public IAsyncRelayCommand ImportClipboardCommand { get; }

    public IAsyncRelayCommand ImportQrClipboardCommand { get; }

    public IAsyncRelayCommand<string> ImportQrFileCommand { get; }

    public IAsyncRelayCommand RemoveSelectedCommand { get; }

    public IAsyncRelayCommand<ServerItemViewModel> ToggleFavoriteCommand { get; }

    public IAsyncRelayCommand<ServerItemViewModel> ConnectServerCommand { get; }

    public IRelayCommand ActivateSelectedCommand { get; }

    public IRelayCommand SelectBestServerCommand { get; }

    public IRelayCommand ResetFiltersCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IRelayCommand ClearStatusCommand { get; }

    public VpnConnectionMode ConnectionMode { get; set; } = VpnConnectionMode.Tunnel;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RefreshFilter();
            }
        }
    }

    public string? ProtocolFilter
    {
        get => _protocolFilter;
        set
        {
            if (SetProperty(ref _protocolFilter, string.IsNullOrWhiteSpace(value) ? null : value))
            {
                RefreshFilter();
            }
        }
    }

    public string? CountryFilter
    {
        get => _countryFilter;
        set
        {
            if (SetProperty(ref _countryFilter, string.IsNullOrWhiteSpace(value) ? null : value))
            {
                RefreshFilter();
            }
        }
    }

    public string? SourceFilter
    {
        get => _sourceFilter;
        set
        {
            if (SetProperty(ref _sourceFilter, string.IsNullOrWhiteSpace(value) ? null : value))
            {
                RefreshFilter();
            }
        }
    }

    public bool FavoritesOnly
    {
        get => _favoritesOnly;
        set
        {
            if (SetProperty(ref _favoritesOnly, value))
            {
                RefreshFilter();
            }
        }
    }

    public ServerStatusFilter StatusFilter
    {
        get => _statusFilter;
        set
        {
            if (SetProperty(ref _statusFilter, value))
            {
                RefreshFilter();
            }
        }
    }

    public ServerSortField SortField
    {
        get => _sortField;
        set
        {
            if (SetProperty(ref _sortField, value))
            {
                RefreshFilter();
            }
        }
    }

    public bool SortDescending
    {
        get => _sortDescending;
        set
        {
            if (SetProperty(ref _sortDescending, value))
            {
                RefreshFilter();
            }
        }
    }

    public ServerGroupField GroupField
    {
        get => _groupField;
        set
        {
            if (SetProperty(ref _groupField, value) && _groupedServers is not null)
            {
                var selectedId = _selectedServer?.Id;
                MarkUserInteraction();
                ApplyGrouping(_groupedServers);
                RestoreSelection(selectedId);
            }
        }
    }

    /// <summary>Представление списка серверов с группировкой по стране или источнику (для ListView.GroupStyle).</summary>
    public System.ComponentModel.ICollectionView GroupedServers
    {
        get
        {
            if (_groupedServers is null)
            {
                _groupedServers = new System.Windows.Data.ListCollectionView(FilteredServers);
                ApplyGrouping(_groupedServers);
            }

            return _groupedServers;
        }
    }

    public static string ResolveGroupKey(ServerItemViewModel server, ServerGroupField field)
    {
        ArgumentNullException.ThrowIfNull(server);
        return field switch
        {
            ServerGroupField.Country => server.CountryGroup,
            ServerGroupField.Source => server.SourceGroup,
            _ => string.Empty,
        };
    }

    private void ApplyGrouping(System.ComponentModel.ICollectionView view)
    {
        view.GroupDescriptions.Clear();
        var property = GroupField switch
        {
            ServerGroupField.Country => nameof(ServerItemViewModel.CountryGroup),
            ServerGroupField.Source => nameof(ServerItemViewModel.SourceGroup),
            _ => null,
        };
        if (property is not null)
        {
            view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(property));
        }

        view.Refresh();
    }

    /// <summary>Строка, выбранная пользователем для просмотра деталей. Не является активным сервером.</summary>
    public ServerItemViewModel? SelectedServer
    {
        get => _selectedServer;
        set
        {
            if (SetProperty(ref _selectedServer, value))
            {
                MarkUserInteraction();
                OnPropertyChanged(nameof(HasSelectedServer));
                OnPropertyChanged(nameof(NoSelectedServer));
                OnPropertyChanged(nameof(IsSelectedServerActive));
                CheckServerCommand.NotifyCanExecuteChanged();
                RemoveSelectedCommand.NotifyCanExecuteChanged();
                ConnectServerCommand.NotifyCanExecuteChanged();
                ActivateSelectedCommand.NotifyCanExecuteChanged();
                SelectedServerChanged?.Invoke(this, value);
            }
        }
    }

    public bool HasSelectedServer => SelectedServer is not null;

    public bool NoSelectedServer => SelectedServer is null;

    public bool IsServerListEmpty => FilteredServers.Count == 0;

    /// <summary>Сервер, выбранный для подключения (хранится в настройках и синхронизируется с Dashboard).</summary>
    public string ActiveServerId
    {
        get => _activeServerId;
        set
        {
            var normalized = value?.Trim() ?? string.Empty;
            if (string.Equals(_activeServerId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _activeServerId = normalized;
            OnPropertyChanged();
            foreach (var server in Servers)
            {
                server.IsActive = IsActiveServerId(server.Id);
            }

            OnPropertyChanged(nameof(IsSelectedServerActive));
            ActivateSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsSelectedServerActive => SelectedServer is not null && IsActiveServerId(SelectedServer.Id);

    public bool HasActiveFilters
    {
        get
        {
            var protocolFilter = NormalizeFilter(ProtocolFilter, _loc.T("AllProtocols"));
            var countryFilter = NormalizeFilter(CountryFilter, _loc.T("AllCountries"));
            var sourceFilter = NormalizeFilter(SourceFilter, _loc.T("AllSources"));
            return !string.IsNullOrWhiteSpace(SearchText)
                || protocolFilter is not null
                || countryFilter is not null
                || sourceFilter is not null
                || FavoritesOnly
                || StatusFilter != ServerStatusFilter.Any;
        }
    }

    public string ResultSummary => _loc.T("ServersResultSummary", FilteredServers.Count, Servers.Count);

    public string SelectedServerId
    {
        get => SelectedServer?.Id ?? string.Empty;
        set
        {
            var server = Servers.FirstOrDefault(candidate => string.Equals(candidate.Id, value, StringComparison.OrdinalIgnoreCase));
            SelectedServer = server;
        }
    }

    public event EventHandler<ServerItemViewModel?>? SelectedServerChanged;

    public event EventHandler<ServerItemViewModel>? ActiveServerRequested;

    public event EventHandler<ServerItemViewModel>? ScrollToServerRequested;

    /// <summary>
    /// Raised before the visible list is rebuilt by a background update; the view can remember
    /// its top row so the viewport does not jump while the user is browsing.
    /// </summary>
    public event EventHandler? BackgroundReorderStarting;

    /// <summary>Raised after a background rebuild so the view can restore the remembered top row.</summary>
    public event EventHandler? BackgroundReorderCompleted;

    public event EventHandler? ServersRefreshed;

    private bool IsActiveServerId(string? serverId) =>
        !string.IsNullOrEmpty(_activeServerId)
        && !string.IsNullOrEmpty(serverId)
        && string.Equals(_activeServerId, serverId, StringComparison.OrdinalIgnoreCase);

    public string ManualServerText
    {
        get => _manualServerText;
        set
        {
            if (SetProperty(ref _manualServerText, value))
            {
                AddManualCommand.NotifyCanExecuteChanged();
            }
        }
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

    /// <summary>Признак ошибки последней операции (используется диалогом добавления сервера).</summary>
    public bool LastOperationFailed { get; private set; }

    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await RunAsync(token => RefreshCoreAsync(token)).ConfigureAwait(true);
    }

    /// <summary>
    /// Full reload triggered by a service event (source sync, auto-check cycle). Unlike the manual
    /// refresh it does not toggle <see cref="IsBusy"/> or clear the status message, and it keeps
    /// the visible rows anchored instead of scrolling back to the selected server.
    /// </summary>
    public async Task RefreshFromBackgroundAsync()
    {
        if (IsBusy)
        {
            return;
        }

        BackgroundReorderStarting?.Invoke(this, EventArgs.Empty);
        try
        {
            await RefreshCoreAsync(CancellationToken.None, preserveStatus: true, scrollToSelection: false).ConfigureAwait(true);
        }
        finally
        {
            BackgroundReorderCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Applies results from the background auto-checker to the loaded list and re-sorts the visible
    /// rows (working servers rise, failed servers sink to the bottom) without a full IPC reload,
    /// without toggling <see cref="IsBusy"/> and without clearing the user's status message.
    /// </summary>
    public void ApplyBackgroundChecks(IReadOnlyList<CheckResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (results.Count == 0 || Servers.Count == 0)
        {
            return;
        }

        var byId = new Dictionary<string, CheckResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var result in results)
        {
            byId[result.ServerId] = result;
        }

        var applied = 0;
        foreach (var server in Servers)
        {
            if (!byId.TryGetValue(server.Id, out var result))
            {
                continue;
            }

            server.ApplyCheck(result with { ErrorSanitized = IpcService.Sanitize(result.ErrorSanitized) });
            applied++;
        }

        if (applied == 0)
        {
            return;
        }

        // The service also emits ServersUpdated around auto-check batches; this list is already
        // current, so the event handler should not schedule an immediate full reload.
        MarkLocalUpdate();
        BackgroundReorderStarting?.Invoke(this, EventArgs.Empty);
        try
        {
            RefreshFilter(markInteraction: false, scrollToSelection: false);
        }
        finally
        {
            BackgroundReorderCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Removes rows for servers deleted by the service in the background (failed auto-check)
    /// without a full IPC reload, keeping the current selection when it still exists.
    /// </summary>
    public void RemoveServers(IReadOnlyCollection<string> serverIds)
    {
        ArgumentNullException.ThrowIfNull(serverIds);
        if (serverIds.Count == 0 || Servers.Count == 0)
        {
            return;
        }

        var removeIds = new HashSet<string>(serverIds, StringComparer.OrdinalIgnoreCase);
        var removed = new List<ServerItemViewModel>();
        foreach (var server in Servers)
        {
            if (removeIds.Contains(server.Id))
            {
                removed.Add(server);
            }
        }

        if (removed.Count == 0)
        {
            return;
        }

        var previousSelectedId = SelectedServer is not null && !removeIds.Contains(SelectedServer.Id)
            ? SelectedServer.Id
            : null;
        foreach (var server in removed)
        {
            Servers.Remove(server);
        }

        RebuildFilterOptions();
        RefreshFilter(previousSelectedId, markInteraction: false, scrollToSelection: false);
        MarkLocalUpdate();
        ServersRefreshed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Загружает список только если он ещё не загружен. Повторный RefreshAsync на каждое
    /// открытие вкладки на 31 тыс. серверов занимает секунды и сбрасывает выбор пользователя.
    /// </summary>
    public Task EnsureLoadedAsync()
    {
        return Servers.Count == 0 && !IsBusy ? RefreshAsync() : Task.CompletedTask;
    }

    /// <summary>Отмечает изменение списка, уже применённое этим экземпляром (проверка, избранное, импорт).</summary>
    public void MarkLocalUpdate() => _lastLocalUpdateAt = DateTimeOffset.UtcNow;

    /// <summary>True, если список недавно обновлён локально и повторный полный запрос по событию сервиса не нужен.</summary>
    public bool WasLocallyUpdatedRecently(TimeSpan window) =>
        window > TimeSpan.Zero && DateTimeOffset.UtcNow - _lastLocalUpdateAt < window;

    /// <summary>True, если пользователь недавно взаимодействовал со списком (клик, фильтр, сортировка).</summary>
    public bool WasUserActiveRecently(TimeSpan window) =>
        window > TimeSpan.Zero && DateTimeOffset.UtcNow - _lastUserInteractionAt < window;

    private void MarkUserInteraction() => _lastUserInteractionAt = DateTimeOffset.UtcNow;

    private async Task RefreshCoreAsync(
        CancellationToken token,
        bool preserveStatus = false,
        bool scrollToSelection = true)
    {
        var previous = Servers.ToDictionary(static server => server.Id, StringComparer.OrdinalIgnoreCase);
        var summaries = await _ipc.ListServersAsync(token).ConfigureAwait(true) ?? [];
        // Фиксируем выбор в момент применения ответа: пока IPC отвечает, пользователь уже мог
        // кликнуть другой сервер, и этот выбор нельзя перетирать.
        var selectedId = SelectedServer?.Id;
        var preferredId = !string.IsNullOrEmpty(selectedId)
            ? selectedId
            : string.IsNullOrEmpty(ActiveServerId) ? null : ActiveServerId;
        var items = new List<ServerItemViewModel>(summaries.Count);
        foreach (var summary in summaries)
        {
            var item = ServerItemViewModel.FromSummary(summary, previous.GetValueOrDefault(summary.Id));
            item.IsActive = IsActiveServerId(item.Id);
            items.Add(item);
        }

        Servers.ReplaceAll(ServerItemViewModel.OrderForDisplay(items));
        RebuildFilterOptions();
        RefreshFilter(preferredId, markInteraction: false, scrollToSelection: scrollToSelection);
        MarkLocalUpdate();
        if (!preserveStatus)
        {
            ClearStatus();
        }

        ServersRefreshed?.Invoke(this, EventArgs.Empty);
    }

    public void ActivateServer(ServerItemViewModel? server)
    {
        server ??= SelectedServer;
        if (server is null)
        {
            return;
        }

        if (!ReferenceEquals(SelectedServer, server))
        {
            SelectedServer = server;
        }

        ActiveServerId = server.Id;
        ActiveServerRequested?.Invoke(this, server);
        SetStatus(_loc.T("CurrentServer") + ": " + server.DisplayName, InfoBarSeverity.Informational);
    }

    private void ActivateSelectedServer()
    {
        ActivateServer(SelectedServer);
    }

    public void SelectBestServer()
    {
        if (FilteredServers.Count == 0)
        {
            return;
        }

        var best = FilteredServers
            .Where(static server => server.IsWorking)
            .OrderBy(static server => server.LatencyMs ?? int.MaxValue)
            .ThenByDescending(static server => server.IsFavorite)
            .ThenBy(static server => server.DisplayName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()
            ?? FilteredServers
                .OrderByDescending(static server => server.IsFavorite)
                .ThenBy(static server => server.LatencyMs ?? int.MaxValue)
                .ThenBy(static server => server.DisplayName, StringComparer.OrdinalIgnoreCase)
                .First();
        SelectedServer = best;
        ActiveServerId = best.Id;
        ActiveServerRequested?.Invoke(this, best);
        SetStatus(_loc.T("BestServerSelected", best.DisplayName), InfoBarSeverity.Informational);
        ScrollToServerRequested?.Invoke(this, best);
    }

    public void ResetFilters()
    {
        if (!string.IsNullOrEmpty(_searchText))
        {
            _searchText = string.Empty;
            OnPropertyChanged(nameof(SearchText));
        }

        SetFilterSilently(ref _protocolFilter, _loc.T("AllProtocols"), nameof(ProtocolFilter));
        SetFilterSilently(ref _countryFilter, _loc.T("AllCountries"), nameof(CountryFilter));
        SetFilterSilently(ref _sourceFilter, _loc.T("AllSources"), nameof(SourceFilter));
        if (_favoritesOnly)
        {
            _favoritesOnly = false;
            OnPropertyChanged(nameof(FavoritesOnly));
        }

        if (_statusFilter != ServerStatusFilter.Any)
        {
            _statusFilter = ServerStatusFilter.Any;
            OnPropertyChanged(nameof(StatusFilter));
        }

        RefreshFilter();
    }

    private async Task CheckSelectedAsync()
    {
        if (SelectedServer is null)
        {
            return;
        }

        var server = SelectedServer;
        await RunAsync(token => CheckOneAsync(server, token)).ConfigureAwait(true);
    }

    private async Task CheckOneAsync(ServerItemViewModel server, CancellationToken cancellationToken)
    {
        SetStatus(_loc.T("CheckingServer", server.DisplayName), InfoBarSeverity.Informational);
        var result = await _ipc.SendAsync<CheckResult>(IpcCommands.CheckServer, IpcClient.StringPayload(server.Id), cancellationToken, SingleCheckTimeout).ConfigureAwait(true)
            ?? CheckResult.Failed(server.Id, CheckFailureKind.RequestFailed, "Empty check result.");
        server.ApplyCheck(VpnClient.Core.Security.SensitiveDataSanitizer.Sanitize(result.ErrorSanitized) is { Length: > 0 } sanitizedError
            ? result with { ErrorSanitized = sanitizedError }
            : result);
        if (result.Success)
        {
            SetStatus(_loc.T("CheckPassed", server.DisplayName), InfoBarSeverity.Success);
        }
        else
        {
            var details = result.ErrorSanitized ?? _loc.T("RiskCheckFailed");
            SetStatus(_loc.T("CheckFailed", server.DisplayName + ": " + details), InfoBarSeverity.Warning);
        }

        RefreshFilter();
        MarkLocalUpdate();
    }

    private async Task CheckAllAsync()
    {
        var results = new List<CheckResult>();
        await RunAsync(async token =>
        {
            SetStatus(_loc.T("CheckingServers"), InfoBarSeverity.Informational);
            results.AddRange(await _ipc.SendAsync<List<CheckResult>>(IpcCommands.CheckAllServers, cancellationToken: token, timeout: Timeout.InfiniteTimeSpan).ConfigureAwait(true) ?? []);
            foreach (var result in results)
            {
                var server = Servers.FirstOrDefault(candidate => string.Equals(candidate.Id, result.ServerId, StringComparison.OrdinalIgnoreCase));
                server?.ApplyCheck(result with { ErrorSanitized = IpcService.Sanitize(result.ErrorSanitized) });
            }

            var ok = results.Count(static result => result.Success);
            SetStatus(_loc.T("ChecksSummary", results.Count, ok), ok == results.Count ? InfoBarSeverity.Success : InfoBarSeverity.Informational);
            RefreshFilter();
            MarkLocalUpdate();
        }).ConfigureAwait(true);
    }

    private async Task AddManualAsync()
    {
        await ImportContentAsync(ManualServerText, addAsSourceIfUrl: false).ConfigureAwait(true);
        if (!LastOperationFailed)
        {
            ManualServerText = string.Empty;
        }
    }

    public async Task ImportContentAsync(string content, bool addAsSourceIfUrl = true)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        var trimmed = content.Trim();
        if (addAsSourceIfUrl && IsSubscriptionUrl(trimmed))
        {
            await RunAsync(async token =>
            {
                await _ipc.SendAsync(IpcCommands.AddSource, new AddSourceRequest { Url = trimmed }, token).ConfigureAwait(true);
                await RefreshCoreAsync(token).ConfigureAwait(true);
                SetStatus(_loc.T("SourceAdded"), InfoBarSeverity.Success);
            }).ConfigureAwait(true);
            return;
        }

        await RunAsync(async token =>
        {
            await _ipc.SendAsync(
                IpcCommands.AddManualServer,
                new ManualServerRequest { ServerOrWireGuardConfig = trimmed },
                token).ConfigureAwait(true);
            await RefreshCoreAsync(token).ConfigureAwait(true);
            SetStatus(_loc.T("ServerAdded"), InfoBarSeverity.Success);
        }).ConfigureAwait(true);
    }

    public async Task ImportClipboardAsync()
    {
        string? text = null;
        try
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                text = System.Windows.Clipboard.GetText();
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Clipboard может быть временно заблокирован.
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            ManualServerText = text;
            await AddManualAsync().ConfigureAwait(true);
        }
    }

    public async Task ImportQrClipboardAsync()
    {
        BitmapSourceSnapshot? snapshot = null;
        try
        {
            if (System.Windows.Clipboard.ContainsImage() && System.Windows.Clipboard.GetImage() is { } image)
            {
                var frozen = image.Clone();
                frozen.Freeze();
                snapshot = new BitmapSourceSnapshot(frozen);
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Clipboard может быть временно заблокирован.
        }

        if (snapshot is null)
        {
            LastOperationFailed = true;
            SetStatus(_loc.T("QrNotFound"), InfoBarSeverity.Warning);
            return;
        }

        var content = _qr.Decode(snapshot.Image);
        if (string.IsNullOrWhiteSpace(content))
        {
            LastOperationFailed = true;
            SetStatus(_loc.T("QrNotFound"), InfoBarSeverity.Warning);
            return;
        }

        SetStatus(_loc.T("QrImported"), InfoBarSeverity.Informational);
        await ImportContentAsync(content, addAsSourceIfUrl: true).ConfigureAwait(true);
    }

    public async Task ImportQrFileAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var content = await _qr.DecodeFileAsync(path, CreateToken()).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(content))
            {
                LastOperationFailed = true;
                SetStatus(_loc.T("QrNotFound"), InfoBarSeverity.Warning);
                return;
            }

            SetStatus(_loc.T("QrImported"), InfoBarSeverity.Informational);
            await ImportContentAsync(content, addAsSourceIfUrl: true).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or UriFormatException)
        {
            LastOperationFailed = true;
            SetStatus(_loc.T("QrNotFound"), InfoBarSeverity.Warning);
        }
    }

    private async Task ConnectServerAsync(ServerItemViewModel? server)
    {
        server ??= SelectedServer;
        if (server is null)
        {
            return;
        }

        if (!ReferenceEquals(SelectedServer, server))
        {
            SelectedServer = server;
        }

        ActiveServerId = server.Id;
        ActiveServerRequested?.Invoke(this, server);

        await RunAsync(async token =>
        {
            await _ipc.SendAsync<ConnectionStatus>(
                IpcCommands.ConnectServer,
                new ConnectRequest { ServerId = server.Id, Mode = ConnectionMode },
                token,
                ConnectTimeout).ConfigureAwait(true);
            SetStatus(_loc.T("CurrentServer") + ": " + server.DisplayName, InfoBarSeverity.Informational);
        }).ConfigureAwait(true);
    }

    private async Task RemoveSelectedAsync()
    {
        if (SelectedServer is null)
        {
            return;
        }

        var id = SelectedServer.Id;
        await RunAsync(async token =>
        {
            await _ipc.SendAsync(IpcCommands.RemoveServer, IpcClient.StringPayload(id), token).ConfigureAwait(true);
            await RefreshCoreAsync(token).ConfigureAwait(true);
            SetStatus(_loc.T("ServerRemoved"), InfoBarSeverity.Success);
        }).ConfigureAwait(true);
    }

    private async Task ToggleFavoriteAsync(ServerItemViewModel? server)
    {
        server ??= SelectedServer;
        if (server is null)
        {
            return;
        }

        var newValue = !server.IsFavorite;
        await RunAsync(async token =>
        {
            await _ipc.SendAsync(
                IpcCommands.SetFavorite,
                new SetFavoriteRequest { ServerId = server.Id, IsFavorite = newValue },
                token).ConfigureAwait(true);
            server.IsFavorite = newValue;
            RefreshFilter();
            MarkLocalUpdate();
        }).ConfigureAwait(true);
    }

    private void RefreshFilter(
        string? preferredSelectedId = null,
        bool markInteraction = true,
        bool scrollToSelection = true)
    {
        if (markInteraction)
        {
            MarkUserInteraction();
        }

        var previousSelectedId = preferredSelectedId ?? SelectedServer?.Id;
        var tokens = SearchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sourceFilter = NormalizeFilter(SourceFilter, _loc.T("AllSources"));
        var protocolFilter = NormalizeFilter(ProtocolFilter, _loc.T("AllProtocols"));
        var countryFilter = NormalizeFilter(CountryFilter, _loc.T("AllCountries"));

        var matching = new List<ServerItemViewModel>();
        foreach (var server in Servers)
        {
            if (protocolFilter is not null && !string.Equals(server.Protocol, protocolFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (countryFilter is not null
                && !string.Equals(server.Country ?? string.Empty, countryFilter, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(server.CountryDisplay, countryFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (sourceFilter is not null && !string.Equals(server.Source ?? string.Empty, sourceFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (FavoritesOnly && !server.IsFavorite)
            {
                continue;
            }

            if (!MatchesStatus(server)
                || !tokens.All(token => MatchesSearchToken(server, token)))
            {
                continue;
            }

            matching.Add(server);
        }

        var ordered = OrderServers(matching);
        // Background batches often update rows without changing their relative position; skip
        // the list Reset in that case so the viewport and selection stay completely still.
        if (!FilteredServers.SequenceEqual(ordered, ReferenceEqualityComparer.Instance))
        {
            FilteredServers.ReplaceAll(ordered);
        }

        RestoreSelection(previousSelectedId, scrollToSelection);
        OnPropertyChanged(nameof(IsServerListEmpty));
        OnPropertyChanged(nameof(ResultSummary));
        OnPropertyChanged(nameof(HasActiveFilters));
        ResetFiltersCommand.NotifyCanExecuteChanged();
        SelectBestServerCommand.NotifyCanExecuteChanged();
        ActivateSelectedCommand.NotifyCanExecuteChanged();
    }

    private void RestoreSelection(string? preferredId, bool scrollToSelection = true)
    {
        var target = string.IsNullOrEmpty(preferredId)
            ? null
            : FilteredServers.FirstOrDefault(candidate => string.Equals(candidate.Id, preferredId, StringComparison.OrdinalIgnoreCase));
        if (target is null && FilteredServers.Count > 0)
        {
            target = FilteredServers[0];
        }

        if (!ReferenceEquals(_selectedServer, target))
        {
            SelectedServer = target;
        }

        // ReplaceAll raises Reset and can clear the ListView selection even if VM still holds the
        // same object; re-notify so the binding restores the highlighted row.
        OnPropertyChanged(nameof(SelectedServer));
        if (scrollToSelection && target is not null)
        {
            ScrollToServerRequested?.Invoke(this, target);
        }
    }

    private bool MatchesStatus(ServerItemViewModel server) => StatusFilter switch
    {
        ServerStatusFilter.Working => server.IsWorking,
        ServerStatusFilter.Failed => server.IsFailed,
        ServerStatusFilter.Unchecked => server.LastCheckedAt is null,
        _ => true,
    };

    private static bool MatchesSearchToken(ServerItemViewModel server, string token) =>
        Contains(server.DisplayName, token)
        || Contains(server.Endpoint, token)
        || Contains(server.Country, token)
        || Contains(server.CountryDisplay, token)
        || Contains(server.CountryCode, token)
        || Contains(server.Source, token)
        || Contains(server.Protocol, token);

    private List<ServerItemViewModel> OrderServers(List<ServerItemViewModel> matching)
    {
        StringComparer comparer = StringComparer.OrdinalIgnoreCase;
        IEnumerable<ServerItemViewModel> ordered = SortField switch
        {
            ServerSortField.Name => SortDescending
                ? matching.OrderByDescending(static server => server.DisplayName, comparer)
                : matching.OrderBy(static server => server.DisplayName, comparer),
            ServerSortField.Latency => SortByLatency(matching, comparer),
            ServerSortField.Country => OrderByText(matching, static server => server.CountryGroup, comparer, SortDescending),
            ServerSortField.Source => OrderByText(matching, static server => server.SourceGroup, comparer, SortDescending),
            ServerSortField.Protocol => OrderByText(matching, static server => server.Protocol, comparer, SortDescending),
            ServerSortField.Status => (SortDescending
                    ? matching.OrderByDescending(ServerItemViewModel.DisplayTier)
                    : matching.OrderBy(ServerItemViewModel.DisplayTier))
                .ThenByDescending(static server => server.IsFavorite)
                .ThenBy(static server => server.LatencyMs ?? int.MaxValue)
                .ThenBy(static server => server.DisplayName, comparer),
            _ => ServerItemViewModel.OrderForDisplay(matching),
        };
        return ordered.ToList();
    }

    /// <summary>
    /// Сортировка по пингу: серверы с измеренным пингом идут первыми (в нужном направлении),
    /// а непроверенные и с ошибкой проверки — всегда в конце, чтобы «0 ms» у сбойных не всплывали наверх.
    /// </summary>
    private List<ServerItemViewModel> SortByLatency(List<ServerItemViewModel> matching, StringComparer comparer)
    {
        var measured = matching.Where(static server => !server.IsFailed && server.LatencyMs is not null).ToList();
        var unmeasured = matching.Where(static server => server.IsFailed || server.LatencyMs is null).ToList();

        var orderedMeasured = SortDescending
            ? measured.OrderByDescending(static server => server.LatencyMs).ThenBy(static server => server.DisplayName, comparer)
            : measured.OrderBy(static server => server.LatencyMs).ThenBy(static server => server.DisplayName, comparer);

        return orderedMeasured.Concat(ServerItemViewModel.OrderForDisplay(unmeasured)).ToList();
    }

    private static IEnumerable<ServerItemViewModel> OrderByText(
        IEnumerable<ServerItemViewModel> servers,
        Func<ServerItemViewModel, string> selector,
        StringComparer comparer,
        bool descending)
    {
        var keyed = servers
            .OrderBy(selector, comparer)
            .ThenBy(static server => server.DisplayName, comparer);
        return descending ? keyed.Reverse() : keyed;
    }

    private static string? NormalizeFilter(string? value, string allLabel)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return string.Equals(trimmed, allLabel, StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }

    private static bool Contains(string? value, string search) =>
        value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;

    private void RebuildFilterOptions(bool ensureSelection = true)
    {
        var protocolSelected = _protocolFilter;
        var countrySelected = _countryFilter;
        var sourceSelected = _sourceFilter;
        var allProtocols = _loc.T("AllProtocols");
        var allCountries = _loc.T("AllCountries");
        var allSources = _loc.T("AllSources");

        var protocols = new[] { nameof(ServerProtocol.VLess), nameof(ServerProtocol.VMess), nameof(ServerProtocol.Trojan), nameof(ServerProtocol.Shadowsocks), nameof(ServerProtocol.WireGuard) };
        var countries = Servers.Select(static server => server.CountryDisplay).Where(static value => !string.IsNullOrWhiteSpace(value));
        var sources = Servers.Select(static server => server.Source).Where(static value => !string.IsNullOrWhiteSpace(value)).Cast<string>();
        ReplaceOptions(ProtocolOptions, [allProtocols, .. protocols]);
        ReplaceOptions(CountryOptions, [allCountries, .. countries.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]);
        ReplaceOptions(SourceOptions, [allSources, .. sources.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]);

        if (!ensureSelection)
        {
            return;
        }

        var nextProtocol = protocols.FirstOrDefault(value => string.Equals(value, protocolSelected, StringComparison.OrdinalIgnoreCase)) ?? allProtocols;
        var nextCountry = FindMatchingCountry(countries, countrySelected, allCountries);
        var nextSource = sources.FirstOrDefault(value => string.Equals(value, sourceSelected, StringComparison.OrdinalIgnoreCase)) ?? allSources;
        SetFilterSilently(ref _protocolFilter, nextProtocol, nameof(ProtocolFilter));
        SetFilterSilently(ref _countryFilter, nextCountry, nameof(CountryFilter));
        SetFilterSilently(ref _sourceFilter, nextSource, nameof(SourceFilter));
    }

    private static string FindMatchingCountry(IEnumerable<string> countries, string? selected, string allCountries)
    {
        if (string.IsNullOrWhiteSpace(selected)
            || string.Equals(selected, allCountries, StringComparison.OrdinalIgnoreCase))
        {
            return allCountries;
        }

        var direct = countries.FirstOrDefault(value => string.Equals(value, selected, StringComparison.OrdinalIgnoreCase));
        return direct ?? allCountries;
    }

    private void SetFilterSilently(ref string? field, string value, string propertyName)
    {
        if (string.Equals(field, value, StringComparison.Ordinal))
        {
            return;
        }

        field = value;
        OnPropertyChanged(propertyName);
    }

    private static void ReplaceOptions(ObservableCollection<string> target, IEnumerable<string> values)
    {
        target.Clear();
        foreach (var value in values)
        {
            target.Add(value);
        }
    }

    private static bool IsSubscriptionUrl(string value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }

    public static bool LooksLikeServerContent(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return trimmed.StartsWith("vless://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("ss://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("wireguard://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("wg://", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("[Interface]", StringComparison.OrdinalIgnoreCase);
    }

    private CancellationToken CreateToken()
    {
        _operationCts?.Cancel();
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        return _operationCts.Token;
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (IsBusy)
        {
            return;
        }

        var token = CreateToken();
        IsBusy = true;
        LastOperationFailed = false;
        try
        {
            await operation(token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            LastOperationFailed = true;
            SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
        }
        catch (TimeoutException)
        {
            LastOperationFailed = true;
            SetStatus(_loc.T("OperationTimedOut"), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            LastOperationFailed = true;
            SetStatus(ErrorText.FromException(ex), InfoBarSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Cancel()
    {
        _operationCts?.Cancel();
    }

    private void NotifyCommandsChanged()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        CheckServerCommand.NotifyCanExecuteChanged();
        CheckAllServersCommand.NotifyCanExecuteChanged();
        AddManualCommand.NotifyCanExecuteChanged();
        ImportClipboardCommand.NotifyCanExecuteChanged();
        ImportQrClipboardCommand.NotifyCanExecuteChanged();
        ImportQrFileCommand.NotifyCanExecuteChanged();
        RemoveSelectedCommand.NotifyCanExecuteChanged();
        ToggleFavoriteCommand.NotifyCanExecuteChanged();
        ConnectServerCommand.NotifyCanExecuteChanged();
        ActivateSelectedCommand.NotifyCanExecuteChanged();
    }

    protected override void OnLanguageChanged()
    {
        RebuildFilterOptions();
        RefreshFilter();
        foreach (var server in Servers)
        {
            server.RaiseDerivedChanged();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        Cancel();
        _operationCts?.Dispose();
        _operationCts = null;
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private sealed record BitmapSourceSnapshot(System.Windows.Media.Imaging.BitmapSource Image);

    private static class ErrorText
    {
        public static string FromException(Exception exception)
        {
            var loc = LocalizationService.Instance;
            if (exception is TimeoutException)
            {
                return loc.T("OperationTimedOut");
            }

            if (exception is IpcException ipc)
            {
                var key = "Error" + ipc.ErrorCode;
                var localized = loc.T(key);
                if (!string.Equals(localized, key, StringComparison.Ordinal))
                {
                    return localized + Details(ipc.Message);
                }

                return ipc.Message;
            }

            return loc.T("OperationFailed") + Details(exception.Message);
        }

        private static string Details(string? message)
        {
            var sanitized = IpcService.Sanitize(message);
            return string.IsNullOrWhiteSpace(sanitized) ? string.Empty : " " + sanitized;
        }
    }
}
