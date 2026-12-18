using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VpnClient.UI.Services;

namespace VpnClient.UI.ViewModels;

public sealed class LogsViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IpcService _ipc;
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly CancellationTokenSource _disposeCts = new();

    private string _searchText = string.Empty;
    private bool _isBusy;
    private string _statusMessage = string.Empty;

    public LogsViewModel(IpcService ipc)
    {
        _ipc = ipc;
        RefreshCommand = new AsyncRelayCommand((CancellationToken token) => RefreshAsync(token), () => !IsBusy);
        ClearViewCommand = new RelayCommand(ClearView);
        CopySanitizedCommand = new RelayCommand(CopySanitized);
    }

    public ObservableCollection<string> Logs { get; } = [];

    public ObservableCollection<string> FilteredLogs { get; } = [];

    public IAsyncRelayCommand RefreshCommand { get; }

    public IRelayCommand ClearViewCommand { get; }

    public IRelayCommand CopySanitizedCommand { get; }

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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, IpcService.Sanitize(value) ?? string.Empty);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var logs = await _ipc.GetLogsAsync(cancellationToken).ConfigureAwait(true) ?? [];
            Logs.Clear();
            foreach (var line in logs.Select(SanitizeLine).Where(static line => line.Length > 0).TakeLast(500))
            {
                Logs.Add(line);
            }

            RebuildFilter();
            StatusMessage = string.Empty;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = _loc.T("OperationCanceled");
        }
        catch (Exception ex)
        {
            StatusMessage = _loc.T("NoService") + " " + (IpcService.Sanitize(ex.Message) ?? string.Empty);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RefreshAsync()
    {
        await RefreshAsync(CancellationToken.None).ConfigureAwait(true);
    }

    public void Add(string? line)
    {
        var sanitized = SanitizeLine(line);
        if (sanitized.Length == 0)
        {
            return;
        }

        Logs.Add(sanitized);
        while (Logs.Count > 5000)
        {
            Logs.RemoveAt(0);
        }

        RebuildFilter();
    }

    public string BuildSanitizedExport()
    {
        return string.Join(Environment.NewLine, Logs.Select(SanitizeLine)) + Environment.NewLine;
    }

    public async Task ExportAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var content = BuildSanitizedExport();
        await File.WriteAllTextAsync(path, content, cancellationToken).ConfigureAwait(true);
    }

    public void CopySanitized()
    {
        try
        {
            System.Windows.Clipboard.SetText(BuildSanitizedExport());
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Clipboard может быть временно заблокирован.
        }
    }

    public void ClearView()
    {
        Logs.Clear();
        FilteredLogs.Clear();
    }

    private static string SanitizeLine(string? line) => IpcService.Sanitize(line) ?? string.Empty;

    private void RebuildFilter()
    {
        FilteredLogs.Clear();
        var search = SearchText.Trim();
        foreach (var line in Logs.Where(line => string.IsNullOrEmpty(search) || line.Contains(search, StringComparison.OrdinalIgnoreCase)))
        {
            FilteredLogs.Add(line);
        }
    }

    public ValueTask DisposeAsync()
    {
        _disposeCts.Cancel();
        _disposeCts.Dispose();
        return ValueTask.CompletedTask;
    }
}
