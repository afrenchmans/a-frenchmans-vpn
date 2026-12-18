using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI.Views;

public partial class SettingsView : System.Windows.Controls.UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is SettingsViewModel vm)
            {
                await vm.InitializeAsync();
            }
        };
    }

    private async void OnExportSanitizedLogsClick(object sender, RoutedEventArgs e)
    {
        if (App.Services.GetService(typeof(LogsViewModel)) is not LogsViewModel logs)
        {
            return;
        }

        await logs.RefreshAsync();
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
                await logs.ExportAsync(dialog.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                MessageBox.Show(Window.GetWindow(this), IpcService.Sanitize(ex.Message) ?? loc.T("OperationFailed"), loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
