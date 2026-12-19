using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.Core.Models;
using VpnClient.UI.Collections;
using VpnClient.UI.Services;

namespace VpnClient.UI.ViewModels;

public sealed class ServersViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IpcService _ipc;
    private readonly QrCodeService _qr;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private string _searchText = string.Empty;
    private string? _protocolFilter;
    private string? _countryFilter;
    private string? _sourceFilter;
    private bool _favoritesOnly;
    private ServerItemViewModel? _selectedServer;
    private string _manualServerText = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _isBusy;
    private CancellationTokenSource? _operationCts;

    public ServersViewModel(IpcService ipc, QrCodeService qr)
    {
        _ipc = ipc;
        _qr = qr;

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        CheckServerCommand = new AsyncRelayCommand(CheckSelectedAsync, () => SelectedServer is not null && !IsBusy);
        CheckAllServersCommand = new AsyncRelayCommand(CheckAllAsync, () => Servers.Count > 0 && !IsBusy);
        AddManualCommand = new AsyncRelayCommand(AddManualAsync, () => !string.IsNullOrWhiteSpace(ManualServerText) && !IsBusy);
        ImportClipboardCommand = new AsyncRelayCommand(ImportClipboardAsync, () => !IsBusy);
        ImportQrClipboardCommand = new AsyncRelayCommand(ImportQrClipboardAsync, () => !IsBusy);
        ImportQrFileCommand = new AsyncRelayCommand<string>(ImportQrFileAsync, _ => !IsBusy);
        RemoveSelectedCommand = new AsyncRelayCommand(RemoveSelectedAsync, () => SelectedServer is not null && !IsBusy);
        ToggleFavoriteCommand = new AsyncRelayCommand<ServerItemViewModel>(ToggleFavoriteAsync, _ => !IsBusy);
        ConnectServerCommand = new AsyncRelayCommand<ServerItemViewModel>(ConnectServerAsync, _ => !IsBusy);
        CancelCommand = new RelayCommand(Cancel);
        ClearStatusCommand = new RelayCommand(() => StatusMessage = string.Empty);
    }

    public BulkObservableCollection<ServerItemViewModel> Servers { get; } = [];

    public BulkObservableCollection<ServerItemViewModel> FilteredServers { get; } = [];

    public IReadOnlyList<string> ProtocolOptions { get; } =
    [
        nameof(ServerProtocol.VLess),
        nameof(ServerProtocol.VMess),
        nameof(ServerProtocol.Trojan),
        nameof(ServerProtocol.Shadowsocks),
        nameof(ServerProtocol.WireGuard),
    ];

    public ObservableCollection<string> CountryOptions { get; } = [];

    public ObservableCollection<string> SourceOptions { get; } = [];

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

    public ServerItemViewModel? SelectedServer
    {
        get => _selectedServer;
        set
        {
            if (SetProperty(ref _selectedServer, value))
            {
                CheckServerCommand.NotifyCanExecuteChanged();
                RemoveSelectedCommand.NotifyCanExecuteChanged();
                SelectedServerChanged?.Invoke(this, value);
            }
        }
    }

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

    public event EventHandler? ServersRefreshed;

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

    public string StatusMessage
    {
        get => _statusMessage;
        set
        {
            var sanitized = IpcService.Sanitize(value) ?? string.Empty;
            SetProperty(ref _statusMessage, sanitized);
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

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "MVVM capability property exposed for UI consumers.")]
    public bool DisableEnableSupported => false;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "MVVM capability property exposed for UI consumers.")]
    public bool RatingHistoryExposed => false;

    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await RunAsync(RefreshCoreAsync).ConfigureAwait(true);
    }

    private async Task RefreshCoreAsync(CancellationToken token)
    {
        var previous = Servers.ToDictionary(static server => server.Id, StringComparer.OrdinalIgnoreCase);
        var summaries = await _ipc.ListServersAsync(token).ConfigureAwait(true) ?? [];
        var selectedId = SelectedServer?.Id;
        var items = summaries
            .Select(summary => ServerItemViewModel.FromSummary(summary, previous.GetValueOrDefault(summary.Id)))
            .ToList();
        Servers.ReplaceAll(ServerItemViewModel.OrderForDisplay(items));

        RebuildFilterOptions();
        RefreshFilter();
        if (selectedId is not null)
        {
            SelectedServerId = selectedId;
        }
        else if (Servers.Count > 0)
        {
            SelectedServer = Servers.First();
        }

        StatusMessage = string.Empty;
        ServersRefreshed?.Invoke(this, EventArgs.Empty);
    }

    public void ActivateServer(ServerItemViewModel? server)
    {
        server ??= SelectedServer;
        if (server is null)
        {
            return;
        }

        SelectedServer = server;
        ActiveServerRequested?.Invoke(this, server);
        StatusMessage = _loc.T("CurrentServer") + ": " + server.DisplayName;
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
        var result = await _ipc.SendAsync<CheckResult>(IpcCommands.CheckServer, IpcClient.StringPayload(server.Id), cancellationToken).ConfigureAwait(true)
            ?? CheckResult.Failed(server.Id, CheckFailureKind.RequestFailed, "Empty check result.");
        server.ApplyCheck(VpnClient.Core.Security.SensitiveDataSanitizer.Sanitize(result.ErrorSanitized) is { Length: > 0 } sanitizedError
            ? result with { ErrorSanitized = sanitizedError }
            : result);
        StatusMessage = result.Success ? _loc.T("StateConnected") : (result.ErrorSanitized ?? _loc.T("RiskCheckFailed"));
        RefreshFilter();
    }

    private async Task CheckAllAsync()
    {
        var results = new List<CheckResult>();
        await RunAsync(async token =>
        {
            results.AddRange(await _ipc.SendAsync<List<CheckResult>>(IpcCommands.CheckAllServers, cancellationToken: token).ConfigureAwait(true) ?? []);
            foreach (var result in results)
            {
                var server = Servers.FirstOrDefault(candidate => string.Equals(candidate.Id, result.ServerId, StringComparison.OrdinalIgnoreCase));
                server?.ApplyCheck(result with { ErrorSanitized = IpcService.Sanitize(result.ErrorSanitized) });
            }

            StatusMessage = $"{results.Count(static result => result.Success)}/{results.Count}";
            RefreshFilter();
        }).ConfigureAwait(true);
    }

    private async Task AddManualAsync()
    {
        await ImportContentAsync(ManualServerText, addAsSourceIfUrl: false).ConfigureAwait(true);
        ManualServerText = string.Empty;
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
                StatusMessage = _loc.T("AddSource");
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
            StatusMessage = _loc.T("AddManualServer");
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
            StatusMessage = _loc.T("QrNotFound");
            return;
        }

        var content = _qr.Decode(snapshot.Image);
        if (string.IsNullOrWhiteSpace(content))
        {
            StatusMessage = _loc.T("QrNotFound");
            return;
        }

        StatusMessage = _loc.T("QrImported");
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
                StatusMessage = _loc.T("QrNotFound");
                return;
            }

            StatusMessage = _loc.T("QrImported");
            await ImportContentAsync(content, addAsSourceIfUrl: true).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or UriFormatException)
        {
            StatusMessage = _loc.T("QrNotFound");
        }
    }

    private async Task ConnectServerAsync(ServerItemViewModel? server)
    {
        server ??= SelectedServer;
        if (server is null)
        {
            return;
        }

        await RunAsync(async token =>
        {
            await _ipc.SendAsync<ConnectionStatus>(
                IpcCommands.ConnectServer,
                new ConnectRequest { ServerId = server.Id, Mode = ConnectionMode },
                token).ConfigureAwait(true);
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
        }).ConfigureAwait(true);
    }

    private void RefreshFilter()
    {
        var selected = SelectedServer;
        var search = SearchText.Trim();
        var sourceFilter = SourceFilter;
        var protocolFilter = ProtocolFilter;
        var countryFilter = CountryFilter;

        var matching = new List<ServerItemViewModel>();
        foreach (var server in Servers)
        {
            if (protocolFilter is not null && !string.Equals(server.Protocol, protocolFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (countryFilter is not null && !string.Equals(server.Country ?? string.Empty, countryFilter, StringComparison.OrdinalIgnoreCase))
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

            if (!string.IsNullOrEmpty(search)
                && !Contains(server.DisplayName, search)
                && !Contains(server.Host, search)
                && !Contains(server.Country, search)
                && !Contains(server.Source, search)
                && !Contains(server.Protocol, search))
            {
                continue;
            }

            matching.Add(server);
        }

        FilteredServers.ReplaceAll(ServerItemViewModel.OrderForDisplay(matching));

        if (selected is not null)
        {
            SelectedServer = FilteredServers.FirstOrDefault(candidate => string.Equals(candidate.Id, selected.Id, StringComparison.OrdinalIgnoreCase))
                ?? selected;
        }
    }

    private static bool Contains(string? value, string search) =>
        value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;

    private void RebuildFilterOptions()
    {
        ReplaceOptions(CountryOptions, Servers.Select(static server => server.Country).Where(static value => !string.IsNullOrWhiteSpace(value)).Cast<string>());
        ReplaceOptions(SourceOptions, Servers.Select(static server => server.Source).Where(static value => !string.IsNullOrWhiteSpace(value)).Cast<string>());
    }

    private static void ReplaceOptions(ObservableCollection<string> target, IEnumerable<string> values)
    {
        var current = target.FirstOrDefault();
        _ = current;
        target.Clear();
        foreach (var value in values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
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
        try
        {
            await operation(token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = _loc.T("OperationCanceled");
        }
        catch (Exception ex)
        {
            StatusMessage = ErrorText.FromException(ex);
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
    }

    public ValueTask DisposeAsync()
    {
        Cancel();
        _operationCts?.Dispose();
        _operationCts = null;
        return ValueTask.CompletedTask;
    }

    private sealed record BitmapSourceSnapshot(System.Windows.Media.Imaging.BitmapSource Image);

    private static class ErrorText
    {
        public static string FromException(Exception exception)
        {
            var loc = LocalizationService.Instance;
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
