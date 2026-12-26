using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI.Views;

public partial class LogsView : System.Windows.Controls.UserControl
{
    private LogsViewModel? _subscribed;

    public LogsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => Detach();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not LogsViewModel vm)
        {
            return;
        }

        // Страница кэшируется и переподключается при навигации: подписку восстанавливаем при каждом Loaded.
        Attach(vm);
        await vm.RefreshAsync();
        ScheduleScrollToEnd();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Attach(e.NewValue as LogsViewModel);
    }

    private void Attach(LogsViewModel? vm)
    {
        if (ReferenceEquals(_subscribed, vm))
        {
            return;
        }

        Detach();
        if (vm is not null)
        {
            _subscribed = vm;
            vm.FilteredLogs.CollectionChanged += OnFilteredLogsChanged;
        }
    }

    private void Detach()
    {
        if (_subscribed is not null)
        {
            _subscribed.FilteredLogs.CollectionChanged -= OnFilteredLogsChanged;
            _subscribed = null;
        }
    }

    private void OnFilteredLogsChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScheduleScrollToEnd();

    private void ScheduleScrollToEnd()
    {
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (DataContext is LogsViewModel { AutoScroll: true } vm && vm.FilteredLogs.Count > 0)
            {
                LogsList.ScrollIntoView(vm.FilteredLogs[^1]);
            }
        });
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not LogsViewModel vm)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        var dialog = new SaveFileDialog
        {
            Filter = loc.T("ExportLogsFilter"),
            FileName = $"vpnclient-sanitized-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.log",
            Title = loc.T("ExportLogs"),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            try
            {
                await vm.ExportAsync(dialog.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                System.Windows.MessageBox.Show(
                    Window.GetWindow(this),
                    IpcService.Sanitize(ex.Message) ?? loc.T("OperationFailed"),
                    loc.T("AppTitle"),
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }
        }
    }
}
