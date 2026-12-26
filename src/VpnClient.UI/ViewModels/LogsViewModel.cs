using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.Input;
using VpnClient.UI.Services;
using Wpf.Ui.Controls;

namespace VpnClient.UI.ViewModels;

public enum LogLevelFilter
{
    All,
    Error,
    Warning,
    Info,
    Debug,
}

public sealed class LogsViewModel : ViewModelBase
{
    private readonly IpcService _ipc;
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly CancellationTokenSource _disposeCts = new();

    private string _searchText = string.Empty;
    private LogLevelFilter _levelFilter = LogLevelFilter.All;
    private bool _autoScroll = true;
    private bool _isBusy;

    public LogsViewModel(IpcService ipc)
    {
        _ipc = ipc;
        RefreshCommand = new AsyncRelayCommand((CancellationToken token) => RefreshAsync(token), () => !IsBusy);
        ClearViewCommand = new RelayCommand(ClearView);
        CopySanitizedCommand = new RelayCommand(CopySanitized);
        CopyAllCommand = new RelayCommand(CopyAll);
    }

    public ObservableCollection<string> Logs { get; } = [];

    public ObservableCollection<string> FilteredLogs { get; } = [];

    public IReadOnlyList<LogLevelFilter> LevelFilters { get; } = Enum.GetValues<LogLevelFilter>();

    public IAsyncRelayCommand RefreshCommand { get; }

    public IRelayCommand ClearViewCommand { get; }

    public IRelayCommand CopySanitizedCommand { get; }

    public IRelayCommand CopyAllCommand { get; }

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

    public LogLevelFilter LevelFilter
    {
        get => _levelFilter;
        set
        {
            if (SetProperty(ref _levelFilter, value))
            {
                RebuildFilter();
            }
        }
    }

    public bool AutoScroll
    {
        get => _autoScroll;
        set => SetProperty(ref _autoScroll, value);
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

    public int VisibleCount => FilteredLogs.Count;

    public int TotalCount => Logs.Count;

    public bool IsLogListEmpty => FilteredLogs.Count == 0;

    public string CountText => _loc.T("LogsCount", VisibleCount, TotalCount);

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
            ClearStatus();
        }
        catch (OperationCanceledException)
        {
            SetStatus(_loc.T("OperationCanceled"), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            SetStatus(_loc.T("NoService") + " " + (IpcService.Sanitize(ex.Message) ?? string.Empty), InfoBarSeverity.Error);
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

    public void CopyAll()
    {
        if (FilteredLogs.Count == 0)
        {
            SetStatus(_loc.T("LogsEmpty"), InfoBarSeverity.Warning);
            return;
        }

        try
        {
            var content = string.Join(Environment.NewLine, FilteredLogs.Select(SanitizeLine)) + Environment.NewLine;
            System.Windows.Clipboard.SetText(content);
            SetStatus(_loc.T("LogsCopied", FilteredLogs.Count), InfoBarSeverity.Success);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            SetStatus(_loc.T("LogCopyFailed"), InfoBarSeverity.Error);
        }
    }

    public void ClearView()
    {
        Logs.Clear();
        FilteredLogs.Clear();
        RaiseCountersChanged();
    }

    private static string SanitizeLine(string? line) => IpcService.Sanitize(line) ?? string.Empty;

    private void RebuildFilter()
    {
        FilteredLogs.Clear();
        var search = SearchText.Trim();
        var level = LevelFilter;
        foreach (var line in Logs.Where(line =>
                     (string.IsNullOrEmpty(search) || line.Contains(search, StringComparison.OrdinalIgnoreCase))
                     && MatchesLevel(line, level)))
        {
            FilteredLogs.Add(line);
        }

        RaiseCountersChanged();
    }

    private static bool MatchesLevel(string line, LogLevelFilter filter)
    {
        if (filter == LogLevelFilter.All)
        {
            return true;
        }

        var level = LogLineClassifier.Classify(line);
        return filter switch
        {
            LogLevelFilter.Error => level == LogLineLevel.Error,
            LogLevelFilter.Warning => level == LogLineLevel.Warning,
            LogLevelFilter.Info => level == LogLineLevel.Info,
            LogLevelFilter.Debug => level == LogLineLevel.Debug,
            _ => true,
        };
    }

    private void RaiseCountersChanged()
    {
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(IsLogListEmpty));
        OnPropertyChanged(nameof(CountText));
    }

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(CountText));
    }

    public override async ValueTask DisposeAsync()
    {
        _disposeCts.Cancel();
        _disposeCts.Dispose();
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
