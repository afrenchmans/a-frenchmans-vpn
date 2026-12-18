using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI.Views;

public partial class LogsView : System.Windows.Controls.UserControl
{
    public LogsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is LogsViewModel vm)
            {
                await vm.RefreshAsync();
            }
        };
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
                MessageBox.Show(
                    Window.GetWindow(this),
                    IpcService.Sanitize(ex.Message) ?? loc.T("OperationFailed"),
                    loc.T("AppTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }
}
