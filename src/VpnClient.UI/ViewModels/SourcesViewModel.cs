using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VpnClient.Contracts;
using VpnClient.UI.Services;

namespace VpnClient.UI.ViewModels;

public sealed class SourcesViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IpcService _ipc;
    private readonly ServersViewModel _servers;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private string _searchText = string.Empty;
    private SourceSummary? _selectedSource;
    private string _addSourceUrl = string.Empty;
    private string _addSourceName = string.Empty;
    private string _sourceType = SourceTypeAuto;
    private int _updateIntervalMinutes = 60;
    private string _manualSourceText = string.Empty;
    private bool _removeSourceServers;
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private CancellationTokenSource? _operationCts;

    public const string SourceTypeAuto = "Auto";
    public const string SourceTypePlainText = "PlainText";
    public const string SourceTypeBase64 = "Base64";
    public const string SourceTypeJson = "Json";
    public const string SourceTypeWireGuard = "WireGuard";

    public SourcesViewModel(IpcService ipc, ServersViewModel servers)
    {
        _ipc = ipc;
        _servers = servers;

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        AddSourceCommand = new AsyncRelayCommand(AddSourceAsync, () => !string.IsNullOrWhiteSpace(AddSourceUrl) && !IsBusy);
        AddCustomSubscriptionCommand = new AsyncRelayCommand(AddSourceAsync, () => !string.IsNullOrWhiteSpace(AddSourceUrl) && !IsBusy);
        AddManualSourceCommand = new AsyncRelayCommand(AddManualSourceAsync, () => !string.IsNullOrWhiteSpace(ManualSourceText) && !IsBusy);
        AddWireGuardSourceCommand = new AsyncRelayCommand(AddWireGuardSourceAsync, () => !string.IsNullOrWhiteSpace(AddSourceUrl) && !IsBusy);
        RemoveSourceCommand = new AsyncRelayCommand(RemoveSourceAsync, () => SelectedSource is not null && !IsBusy);
        RefreshSourceCommand = new AsyncRelayCommand(RefreshSourceAsync, () => SelectedSource is not null && !IsBusy);
        RefreshAllSourcesCommand = new AsyncRelayCommand(RefreshAllSourcesAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(Cancel);
    }

    public ObservableCollection<SourceSummary> Sources { get; } = [];

    public ObservableCollection<SourceSummary> FilteredSources { get; } = [];

    public ObservableCollection<string> SourceTypes { get; } =
    [
        SourceTypeAuto,
        SourceTypePlainText,
        SourceTypeBase64,
        SourceTypeJson,
        SourceTypeWireGuard,
    ];

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand AddSourceCommand { get; }

    public IAsyncRelayCommand AddCustomSubscriptionCommand { get; }

    public IAsyncRelayCommand AddManualSourceCommand { get; }

    public IAsyncRelayCommand AddWireGuardSourceCommand { get; }

    public IAsyncRelayCommand RemoveSourceCommand { get; }

    public IAsyncRelayCommand RefreshSourceCommand { get; }

    public IAsyncRelayCommand RefreshAllSourcesCommand { get; }

    public IRelayCommand CancelCommand { get; }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "MVVM capability property exposed for UI consumers.")]
    public bool EnableDisableSupported => false;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "MVVM capability property exposed for UI consumers.")]
    public bool SourceTypeListExposed => false;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RebuildFilter();
            }
        }
    }

    public SourceSummary? SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (SetProperty(ref _selectedSource, value))
            {
                RemoveSourceCommand.NotifyCanExecuteChanged();
                RefreshSourceCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string AddSourceUrl
    {
        get => _addSourceUrl;
        set
        {
            if (SetProperty(ref _addSourceUrl, value))
            {
                AddSourceCommand.NotifyCanExecuteChanged();
                AddCustomSubscriptionCommand.NotifyCanExecuteChanged();
                AddWireGuardSourceCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string AddSourceName
    {
        get => _addSourceName;
        set => SetProperty(ref _addSourceName, value);
    }

    public string SourceType
    {
        get => _sourceType;
        set => SetProperty(ref _sourceType, value);
    }

    public int UpdateIntervalMinutes
    {
        get => _updateIntervalMinutes;
        set => SetProperty(ref _updateIntervalMinutes, Math.Max(1, value));
    }

    public string ManualSourceText
    {
        get => _manualSourceText;
        set
        {
            if (SetProperty(ref _manualSourceText, value))
            {
                AddManualSourceCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool RemoveSourceServers
    {
        get => _removeSourceServers;
        set => SetProperty(ref _removeSourceServers, value);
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

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, IpcService.Sanitize(value) ?? string.Empty);
    }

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
        var selectedId = SelectedSource?.Id;
        var sources = await _ipc.ListSourcesAsync(token).ConfigureAwait(true) ?? [];
        Sources.Clear();
        foreach (var source in sources.OrderBy(static source => source.Name, StringComparer.OrdinalIgnoreCase))
        {
            Sources.Add(source);
        }

        RebuildFilter();
        if (selectedId is not null)
        {
            SelectedSource = Sources.FirstOrDefault(source => source.Id == selectedId);
        }
        else if (Sources.Count > 0)
        {
            SelectedSource = Sources.First();
        }
    }

    private async Task AddSourceAsync()
    {
        await AddSourceCoreAsync(SourceType).ConfigureAwait(true);
    }

    private async Task AddSourceCoreAsync(string sourceType)
    {
        if (string.IsNullOrWhiteSpace(AddSourceUrl))
        {
            return;
        }

        await RunAsync(async token =>
        {
            await _ipc.SendAsync(
                IpcCommands.AddSource,
                new AddSourceRequest
                {
                    Url = AddSourceUrl.Trim(),
                    Name = string.IsNullOrWhiteSpace(AddSourceName) ? null : AddSourceName.Trim(),
                    UpdateIntervalMinutes = UpdateIntervalMinutes,
                    SourceType = sourceType,
                },
                token).ConfigureAwait(true);
            AddSourceUrl = string.Empty;
            AddSourceName = string.Empty;
            await RefreshCoreAsync(token).ConfigureAwait(true);
            await _servers.RefreshAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task AddWireGuardSourceAsync()
    {
        await AddSourceCoreAsync(SourceTypeWireGuard).ConfigureAwait(true);
    }

    private async Task AddManualSourceAsync()
    {
        if (string.IsNullOrWhiteSpace(ManualSourceText))
        {
            return;
        }

        await RunAsync(async token =>
        {
            await _ipc.SendAsync(
                IpcCommands.AddManualServer,
                new ManualServerRequest { ServerOrWireGuardConfig = ManualSourceText.Trim() },
                token).ConfigureAwait(true);
            ManualSourceText = string.Empty;
            await _servers.RefreshAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task RemoveSourceAsync()
    {
        if (SelectedSource is null)
        {
            return;
        }

        var id = SelectedSource.Id;
        await RunAsync(async token =>
        {
            await _ipc.SendAsync(
                IpcCommands.RemoveSource,
                new SourceIdRequest { SourceId = id, RemoveServers = RemoveSourceServers },
                token).ConfigureAwait(true);
            await RefreshCoreAsync(token).ConfigureAwait(true);
            await _servers.RefreshAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task RefreshSourceAsync()
    {
        if (SelectedSource is null)
        {
            return;
        }

        var id = SelectedSource.Id;
        await RunAsync(async token =>
        {
            await _ipc.SendAsync(IpcCommands.RefreshSource, IpcClient.StringPayload(id), token).ConfigureAwait(true);
            await RefreshCoreAsync(token).ConfigureAwait(true);
            await _servers.RefreshAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task RefreshAllSourcesAsync()
    {
        await RunAsync(async token =>
        {
            await _ipc.SendAsync(IpcCommands.RefreshAllSources, cancellationToken: token).ConfigureAwait(true);
            await RefreshCoreAsync(token).ConfigureAwait(true);
            await _servers.RefreshAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private void RebuildFilter()
    {
        FilteredSources.Clear();
        var search = SearchText.Trim();
        foreach (var source in Sources.Where(source =>
                     string.IsNullOrEmpty(search)
                     || source.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                     || source.Url.Contains(search, StringComparison.OrdinalIgnoreCase)
                     || (source.LastError?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            FilteredSources.Add(source);
        }
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (IsBusy)
        {
            return;
        }

        _operationCts?.Cancel();
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var token = _operationCts.Token;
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
            var message = ex is IpcException ipc ? ipc.Message : ex.Message;
            StatusMessage = IpcService.Sanitize(message) ?? _loc.T("OperationFailed");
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
        AddSourceCommand.NotifyCanExecuteChanged();
        AddCustomSubscriptionCommand.NotifyCanExecuteChanged();
        AddManualSourceCommand.NotifyCanExecuteChanged();
        AddWireGuardSourceCommand.NotifyCanExecuteChanged();
        RemoveSourceCommand.NotifyCanExecuteChanged();
        RefreshSourceCommand.NotifyCanExecuteChanged();
        RefreshAllSourcesCommand.NotifyCanExecuteChanged();
    }

    public ValueTask DisposeAsync()
    {
        Cancel();
        _operationCts?.Dispose();
        _operationCts = null;
        return ValueTask.CompletedTask;
    }
}
