using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using VpnClient.Contracts;
using VpnClient.UI.Services;
using Wpf.Ui.Controls;

namespace VpnClient.UI.ViewModels;

public enum SourceAddMode
{
    Url,
    Manual,
}

public sealed class SourcesViewModel : ViewModelBase
{
    private readonly IpcService _ipc;
    private readonly ServersViewModel _servers;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private string _searchText = string.Empty;
    private SourceItemViewModel? _selectedSource;
    private SourceAddMode _addMode = SourceAddMode.Url;
    private string _addSourceUrl = string.Empty;
    private string _addSourceName = string.Empty;
    private string _sourceType = SourceTypeAuto;
    private int _updateIntervalMinutes = 60;
    private string _manualSourceText = string.Empty;
    private bool _removeSourceServers;
    private bool _isBusy;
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
        AddSourceCommand = new AsyncRelayCommand(AddSourceAsync, () => IsUrlMode && !string.IsNullOrWhiteSpace(AddSourceUrl) && !IsBusy);
        AddManualSourceCommand = new AsyncRelayCommand(AddManualSourceAsync, () => IsManualMode && !string.IsNullOrWhiteSpace(ManualSourceText) && !IsBusy);
        RemoveSourceCommand = new AsyncRelayCommand(RemoveSourceAsync, () => SelectedSource is not null && !IsBusy);
        RefreshSourceCommand = new AsyncRelayCommand(RefreshSourceAsync, () => SelectedSource is not null && !IsBusy);
        RefreshRowCommand = new AsyncRelayCommand<SourceItemViewModel>(RefreshRowAsync, item => item is not null && !IsBusy);
        RefreshAllSourcesCommand = new AsyncRelayCommand(RefreshAllSourcesAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(Cancel);
    }

    public ObservableCollection<SourceItemViewModel> Sources { get; } = [];

    public ObservableCollection<SourceItemViewModel> FilteredSources { get; } = [];

    public ObservableCollection<string> SourceTypes { get; } =
    [
        SourceTypeAuto,
        SourceTypePlainText,
        SourceTypeBase64,
        SourceTypeJson,
        SourceTypeWireGuard,
    ];

    public IReadOnlyList<SourceAddMode> AddModes { get; } = Enum.GetValues<SourceAddMode>();

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand AddSourceCommand { get; }

    public IAsyncRelayCommand AddManualSourceCommand { get; }

    public IAsyncRelayCommand RemoveSourceCommand { get; }

    public IAsyncRelayCommand RefreshSourceCommand { get; }

    public IAsyncRelayCommand<SourceItemViewModel> RefreshRowCommand { get; }

    public IAsyncRelayCommand RefreshAllSourcesCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public SourceAddMode AddMode
    {
        get => _addMode;
        set
        {
            if (SetProperty(ref _addMode, value))
            {
                OnPropertyChanged(nameof(IsUrlMode));
                OnPropertyChanged(nameof(IsManualMode));
                NotifyCommandsChanged();
            }
        }
    }

    public bool IsUrlMode
    {
        get => AddMode == SourceAddMode.Url;
        set
        {
            if (value)
            {
                AddMode = SourceAddMode.Url;
            }
        }
    }

    public bool IsManualMode
    {
        get => AddMode == SourceAddMode.Manual;
        set
        {
            if (value)
            {
                AddMode = SourceAddMode.Manual;
            }
        }
    }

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

    public SourceItemViewModel? SelectedSource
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

    public bool IsSourceListEmpty => FilteredSources.Count == 0;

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

    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await RunAsync(async token =>
        {
            await RefreshCoreAsync(token).ConfigureAwait(true);
            ClearStatus();
        }).ConfigureAwait(true);
    }

    private async Task RefreshCoreAsync(CancellationToken token)
    {
        var selectedId = SelectedSource?.Id;
        var sources = await _ipc.ListSourcesAsync(token).ConfigureAwait(true) ?? [];
        var existing = Sources.ToDictionary(static source => source.Id, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<SourceItemViewModel>();
        foreach (var source in sources.OrderBy(static source => source.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (existing.Remove(source.Id, out var item))
            {
                item.Update(source);
            }
            else
            {
                item = new SourceItemViewModel(source);
            }

            ordered.Add(item);
        }

        Sources.Clear();
        foreach (var item in ordered)
        {
            Sources.Add(item);
        }

        RebuildFilter();
        if (selectedId is not null)
        {
            SelectedSource = Sources.FirstOrDefault(source => string.Equals(source.Id, selectedId, StringComparison.OrdinalIgnoreCase));
        }

        SelectedSource ??= FilteredSources.FirstOrDefault() ?? Sources.FirstOrDefault();
    }

    private async Task AddSourceAsync()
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
                    SourceType = SourceType,
                },
                token).ConfigureAwait(true);
            AddSourceUrl = string.Empty;
            AddSourceName = string.Empty;
            await RefreshCoreAsync(token).ConfigureAwait(true);
            await _servers.RefreshAsync().ConfigureAwait(true);
            SetStatus(_loc.T("SourceAdded"), InfoBarSeverity.Success);
        }).ConfigureAwait(true);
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
            SetStatus(_loc.T("ServerAdded"), InfoBarSeverity.Success);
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
            SetStatus(_loc.T("SourceRemoved"), InfoBarSeverity.Success);
        }).ConfigureAwait(true);
    }

    private async Task RefreshSourceAsync()
    {
        var source = SelectedSource;
        if (source is null)
        {
            return;
        }

        await RefreshRowAsync(source).ConfigureAwait(true);
    }

    private async Task RefreshRowAsync(SourceItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var id = item.Id;
        await RunAsync(async token =>
        {
            item.ClearOperationError();
            item.IsRefreshing = true;
            try
            {
                await _ipc.SendAsync(IpcCommands.RefreshSource, IpcClient.StringPayload(id), token).ConfigureAwait(true);
                await RefreshCoreAsync(token).ConfigureAwait(true);
                await _servers.RefreshAsync().ConfigureAwait(true);
                SetStatus(_loc.T("SourcesRefreshed"), InfoBarSeverity.Success);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                item.SetOperationError(DescribeError(ex));
                throw;
            }
            finally
            {
                item.IsRefreshing = false;
                foreach (var source in Sources.Where(source => string.Equals(source.Id, id, StringComparison.OrdinalIgnoreCase)))
                {
                    source.IsRefreshing = false;
                }
            }
        }).ConfigureAwait(true);
    }

    private async Task RefreshAllSourcesAsync()
    {
        await RunAsync(async token =>
        {
            foreach (var source in Sources)
            {
                source.ClearOperationError();
                source.IsRefreshing = true;
            }

            try
            {
                await _ipc.SendAsync(IpcCommands.RefreshAllSources, cancellationToken: token).ConfigureAwait(true);
                await RefreshCoreAsync(token).ConfigureAwait(true);
                await _servers.RefreshAsync().ConfigureAwait(true);
                SetStatus(_loc.T("SourcesRefreshed"), InfoBarSeverity.Success);
            }
            finally
            {
                foreach (var source in Sources)
                {
                    source.IsRefreshing = false;
                }
            }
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

        OnPropertyChanged(nameof(IsSourceListEmpty));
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
            SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            SetStatus(DescribeError(ex), InfoBarSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string DescribeError(Exception exception)
    {
        var message = exception is IpcException ipc ? ipc.Message : exception.Message;
        return IpcService.Sanitize(message) ?? LocalizationService.Instance.T("OperationFailed");
    }

    private void Cancel()
    {
        _operationCts?.Cancel();
    }

    private void NotifyCommandsChanged()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        AddSourceCommand.NotifyCanExecuteChanged();
        AddManualSourceCommand.NotifyCanExecuteChanged();
        RemoveSourceCommand.NotifyCanExecuteChanged();
        RefreshSourceCommand.NotifyCanExecuteChanged();
        RefreshRowCommand.NotifyCanExecuteChanged();
        RefreshAllSourcesCommand.NotifyCanExecuteChanged();
    }

    protected override void OnLanguageChanged()
    {
        foreach (var source in Sources)
        {
            source.RaiseLocalizationChanged();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        Cancel();
        _operationCts?.Dispose();
        _operationCts = null;
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
